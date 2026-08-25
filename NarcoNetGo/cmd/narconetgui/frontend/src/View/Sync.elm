module View.Sync exposing (view)

{-| Bringing this install in step with the server.

The question is the in-game client's, word for word: CONTINUE, SKIP UPDATE and
"Keep deleted files". A player who has answered it once in the game should not
have to work out a second dialect of it here.

-}

import Html exposing (Html, button, div, input, label, li, p, span, text, ul)
import Html.Attributes exposing (checked, class, classList, disabled, title, type_)
import Html.Events exposing (onCheck, onClick)
import Model exposing (Model)
import Msg exposing (Msg(..))
import Sync exposing (State(..))


view : Model -> Html Msg
view model =
    div [ class "sync" ]
        [ case model.sync of
            Idle ->
                idle model

            Running ->
                waiting "Comparing this install against the server…"

            Confirming plan ->
                confirm model plan

            Applying progress ->
                applying progress

            Done result ->
                finished result

            Stopped reason ->
                div []
                    [ p [ class "reason is-bad" ] [ text reason ]
                    , div [ class "sync-actions" ] [ start model "Try again" ]
                    ]
        , log model
        ]


{-| Nothing has run yet. Without a game install there is nothing to sync, and
saying so beats a button that only fails.
-}
idle : Model -> Html Msg
idle model =
    if model.local.found then
        div []
            [ p [] [ text "Check this install against the server and bring it in step." ]
            , div [ class "sync-actions" ] [ start model "Check for changes" ]
            ]

    else
        div [ class "empty" ]
            [ p [] [ text "No game data here" ]
            , p [ class "muted" ]
                [ text "This window is not inside a game install, so there is nothing to sync." ]
            ]


start : Model -> String -> Html Msg
start model caption =
    button
        [ class "button"
        , disabled (not model.local.found)
        , onClick StartSync
        ]
        [ text caption ]


waiting : String -> Html Msg
waiting message =
    div [ class "sync-waiting" ] [ p [] [ text message ] ]


{-| The in-game client's update window.

CONTINUE takes everything. SKIP UPDATE is not a cancel — it applies what the
server pins and declines the rest — so it only appears when there is something
optional for it to decline.

-}
confirm : Model -> Sync.Plan -> Html Msg
confirm model plan =
    div [ class "confirm" ]
        [ p [ class "confirm-title" ] [ text "Installed mods do not match server" ]
        , p [ class "confirm-message" ] [ text "Would you like to update?" ]
        , p [ class "confirm-summary" ] [ text (Sync.summary plan) ]
        , changes plan
        , if Sync.keepDeletedOffered plan then
            label
                [ class "confirm-keep"
                , title "Enforced deletions will still be applied."
                ]
                [ input [ type_ "checkbox", checked model.keepDeleted, onCheck KeepDeletedChanged ] []
                , text "Keep deleted files"
                ]

          else
            text ""
        , div [ class "sync-actions" ]
            [ if Sync.canSkip plan then
                button
                    [ class "button is-quiet"
                    , title "Enforced updates will still be downloaded."
                    , onClick (AnswerSync True True)
                    ]
                    [ text "SKIP UPDATE" ]

              else
                text ""
            , button [ class "button", onClick (AnswerSync True False) ] [ text "CONTINUE" ]
            ]
        ]


{-| Optional first, then required, as the in-game client lists them.
-}
changes : Sync.Plan -> Html Msg
changes plan =
    div [ class "confirm-changes" ]
        [ group "" plan.optional
        , group "Required by the server" plan.required
        ]


{-| Capped: a first sync can be thousands of files, and a list that long is
not read, only scrolled past.
-}
group : String -> List String -> Html Msg
group heading paths =
    if List.isEmpty paths then
        text ""

    else
        div [ class "confirm-group" ]
            [ if String.isEmpty heading then
                text ""

              else
                p [ class "confirm-heading" ] [ text heading ]
            , ul [] (List.map (\path -> li [] [ text path ]) (List.take 12 paths))
            , case List.length paths - 12 of
                more ->
                    if more > 0 then
                        p [ class "muted" ] [ text ("… " ++ String.fromInt more ++ " more") ]

                    else
                        text ""
            ]


applying : Sync.Progress -> Html Msg
applying progress =
    div [ class "sync-progress" ]
        [ div [ class "sync-progress-head" ]
            [ span [] [ text progress.action ]
            , span [ class "muted" ]
                [ text (String.fromInt progress.done ++ "/" ++ String.fromInt progress.total) ]
            ]
        , div [ class "bar" ] [ div [ class "bar-fill", barWidth progress ] [] ]
        , p [ class "sync-progress-path" ] [ text progress.path ]
        ]


barWidth : Sync.Progress -> Html.Attribute Msg
barWidth progress =
    if progress.total <= 0 then
        Html.Attributes.style "width" "0%"

    else
        Html.Attributes.style "width"
            (String.fromInt (progress.done * 100 // progress.total) ++ "%")


finished : Sync.Result -> Html Msg
finished result =
    div []
        [ p [ class "confirm-title" ] [ text "In step with the server" ]
        , p []
            [ text
                (String.fromInt result.downloaded
                    ++ " downloaded · "
                    ++ String.fromInt result.deleted
                    ++ " deleted"
                )
            ]
        , problems result.problems
        , div [ class "sync-actions" ]
            [ button [ class "button is-quiet", onClick ClearSync ] [ text "Clear" ] ]
        ]


problems : List String -> Html Msg
problems entries =
    if List.isEmpty entries then
        text ""

    else
        div [ class "notes" ]
            (List.map (\entry -> p [ class "note" ] [ text entry ]) entries)


{-| What the run said as it went, newest last, so it reads as a transcript.
-}
log : Model -> Html Msg
log model =
    if List.isEmpty model.syncLog then
        text ""

    else
        div [ class "sync-log" ]
            (List.map
                (\note ->
                    p
                        [ class "sync-line"
                        , classList [ ( "is-warn", note.level == "warn" ), ( "is-heading", note.level == "heading" ) ]
                        ]
                        [ text note.text ]
                )
                model.syncLog
            )
