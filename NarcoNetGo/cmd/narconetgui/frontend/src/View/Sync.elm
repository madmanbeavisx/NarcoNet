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
        [ facts model
        , case model.sync of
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

            InStep ->
                inStep

            Stopped reason ->
                div []
                    [ p [ class "reason is-bad" ] [ text reason ]
                    , div [ class "sync-actions" ] [ start model "Try again" ]
                    ]
        , log model
        ]


{-| What the run is working against: which install, which server, which settings
file.

Its own panel at the top rather than the first few lines of the log. These do
not happen, they simply are, and down there they scrolled away under the file
list and had to be hunted for in a second scrollbar.

-}
facts : Model -> Html Msg
facts model =
    if List.isEmpty model.syncFacts then
        text ""

    else
        div [ class "facts" ] (List.map fact model.syncFacts)


fact : Sync.Fact -> Html Msg
fact held =
    div [ class "fact" ]
        [ span [ class "fact-label" ] [ text held.label ]
        , span [ class "fact-value" ] [ text held.value ]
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
group : String -> List Sync.Change -> Html Msg
group heading entries =
    if List.isEmpty entries then
        text ""

    else
        div [ class "confirm-group" ]
            [ if String.isEmpty heading then
                text ""

              else
                p [ class "confirm-heading" ] [ text heading ]
            , ul [] (List.map line (List.take shown entries))
            , if List.length entries > shown then
                p [ class "muted" ]
                    [ text ("… " ++ String.fromInt (List.length entries - shown) ++ " more") ]

              else
                text ""
            ]


shown : Int
shown =
    12


{-| The mark is coloured, the path is not. A line of coloured text is harder to
read than black text with one coloured character in front of it, and a list of
them reads as a wall rather than as a column that can be scanned.
-}
line : Sync.Change -> Html Msg
line change =
    li []
        [ span [ class ("mark mark-" ++ kindClass change.kind) ] [ text (Sync.mark change.kind) ]
        , span [ class "change-path" ] [ text change.path ]
        ]


kindClass : Sync.Kind -> String
kindClass kind =
    case kind of
        Sync.Added ->
            "add"

        Sync.Updated ->
            "update"

        Sync.Removed ->
            "delete"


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


{-| A comparison found nothing to do.

The one place this window says it is in step, because it is the one place
something checked. Everywhere else it can only say what it did.

-}
inStep : Html Msg
inStep =
    div []
        [ p [ class "confirm-title" ] [ text "In step with the server" ]
        , p [ class "muted" ] [ text "Every file matches what the server holds." ]
        , div [ class "sync-actions" ]
            [ button [ class "button is-quiet", onClick ClearSync ] [ text "Clear" ] ]
        ]


{-| What the run did — not what state the install is now in.

Finishing a sync is not the same as being in step: a file that would not
download is still wrong afterwards, and the comparison that would prove
otherwise has not been run since. So this counts what happened, names what did
not, and offers to go and look again.

-}
finished : Sync.Result -> Html Msg
finished result =
    div []
        [ p [ class "confirm-title" ]
            [ text
                (if List.isEmpty result.failed then
                    "Sync complete"

                 else
                    "Sync incomplete"
                )
            ]
        , p [] [ text (tally result) ]
        , failures result.failed
        , problems (unlisted result)
        , div [ class "sync-actions" ]
            [ button [ class "button is-quiet", onClick ClearSync ] [ text "Clear" ]
            , button [ class "button", onClick StartSync ] [ text "Check again" ]
            ]
        ]


tally : Sync.Result -> String
tally result =
    String.join " · "
        (List.filterMap identity
            [ Just (String.fromInt result.downloaded ++ " downloaded")
            , Just (String.fromInt result.deleted ++ " deleted")
            , case List.length result.failed of
                0 ->
                    Nothing

                count ->
                    Just (String.fromInt count ++ " failed")
            ]
        )


{-| Which files did not happen, marked the way the plan marked them.
-}
failures : List Sync.Failure -> Html Msg
failures entries =
    if List.isEmpty entries then
        text ""

    else
        div [ class "confirm-group" ]
            [ p [ class "confirm-heading" ] [ text "Could not be applied" ]
            , ul []
                (List.map
                    (\failure ->
                        li [ class "failure" ]
                            [ span [ class ("mark mark-" ++ failedClass failure.action) ]
                                [ text (failedMark failure.action) ]
                            , span [ class "change-path" ] [ text failure.path ]
                            , span [ class "failure-reason" ] [ text failure.reason ]
                            ]
                    )
                    entries
                )
            ]


failedMark : String -> String
failedMark action =
    case action of
        "delete" ->
            "-"

        "create" ->
            "+"

        _ ->
            "+"


failedClass : String -> String
failedClass action =
    if action == "delete" then
        "delete"

    else
        "add"


{-| Problems with no file of their own — ownership, a manifest that would not
parse. The per-file ones are already listed above.
-}
unlisted : Sync.Result -> List String
unlisted result =
    let
        named : List String
        named =
            List.map .path result.failed
    in
    List.filter (\entry -> not (List.any (\path -> String.contains path entry) named)) result.problems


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
