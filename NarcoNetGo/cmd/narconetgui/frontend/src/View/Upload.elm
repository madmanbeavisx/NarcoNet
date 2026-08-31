module View.Upload exposing (view)

{-| The queue. Each archive is a card that moves through sending, then what it
would do, then what it did — in place, so dropping several at once reads as one
list rather than a stack of dialogs.
-}

import Html exposing (Html, button, div, p, span, text)
import Html.Attributes exposing (attribute, class)
import Html.Events exposing (onClick)
import Model exposing (Auth(..), Model)
import Msg exposing (Msg(..))
import Upload exposing (Job, State(..))
import View.Format as Format
import View.Login


view : Model -> Html Msg
view model =
    case model.auth of
        SignedIn _ ->
            div []
                [ dropZone
                , div [ class "jobs" ] (List.map (card model) model.jobs)
                ]

        _ ->
            View.Login.view model


{-| `data-file-drop-target` is not decoration: the Wails runtime looks up the
element under the cursor and throws the drop away unless it finds that
attribute on it or an ancestor. Without it nothing reaches Go at all.
-}
dropZone : Html Msg
dropZone =
    button [ class "drop", attribute "data-file-drop-target" "", onClick ChooseFiles ]
        [ p [] [ text "Drop .zip or .7z archives here" ]
        , p [ class "muted" ] [ text "or click to browse" ]
        ]


{-| A bar for the two steps that take long enough to watch: reading the archive
here, and pushing it across.

Nothing at all until the first update arrives, rather than an empty bar: a bar
sitting at zero says the work has stalled, where no bar says it has not started
reporting yet.

-}
progress : Job -> Html Msg
progress job =
    case job.progress of
        Nothing ->
            text ""

        Just held ->
            div [ class "job-progress" ]
                [ div [ class "bar" ] [ div [ class "bar-fill", width held ] [] ]
                , span [ class "muted" ] [ text (Format.count held.done "of " ++ String.fromInt held.total) ]
                ]


width : Upload.Progress -> Html.Attribute Msg
width held =
    if held.total <= 0 then
        Html.Attributes.style "width" "0%"

    else
        Html.Attributes.style "width" (String.fromInt (held.done * 100 // held.total) ++ "%")


card : Model -> Job -> Html Msg
card model job =
    div [ class "job" ]
        [ div [ class "job-head" ]
            [ span [ class "job-name" ] [ text job.name ]
            , span [ class "job-state" ] [ text (summary job) ]
            ]
        , body model job
        ]


{-| What this archive asks for that nothing would provide.

Worked out here rather than kept on the job, so clearing one card that was going
to provide something updates what the others say about it.

-}
missing : Model -> Job -> List String
missing model job =
    Upload.unmet model.plugins model.jobs job
        |> List.map
            (\needed ->
                "Needs "
                    ++ needed.guid
                    ++ floor needed.minimum
                    ++ ", and this server does not provides it"
            )


floor : String -> String
floor minimum =
    if String.isEmpty minimum then
        ""

    else
        " " ++ minimum ++ " or later"


{-| Which of the four steps this archive is on.

Named for the step rather than for a verb, because two of them happen here and
two happen on the server, and "checking" alone does not say which end is doing
it or what it would mean to fail.

-}
summary : Job -> String
summary job =
    case job.state of
        Waiting ->
            "in the queue"

        Inspecting ->
            "1/4 checking here"

        Checked ->
            "waiting to upload"

        Sending ->
            "2/4 uploading"

        Staged plan ->
            "3/4 checked by the server · "
                ++ Format.count (List.length plan.files) "file"
                ++ " · "
                ++ Format.bytes plan.bytes

        Installing ->
            "4/4 installing on the server"

        Installed report ->
            case report.failure of
                Just _ ->
                    "stopped part way"

                Nothing ->
                    "installed " ++ Format.count report.installed "file"

        Refused _ ->
            "refused"


body : Model -> Job -> Html Msg
body model job =
    case job.state of
        -- Nothing has started, so dropping one by mistake is still undoable.
        Waiting ->
            removable job

        Inspecting ->
            progress job

        -- Nothing has been sent yet either, and the queue reads everything before it sends anything.
        Checked ->
            removable job

        Sending ->
            progress job

        Installing ->
            text ""

        Staged plan ->
            div []
                [ div [ class "notes" ] (List.map note (Upload.warnings plan ++ missing model job))
                , div [ class "job-actions" ]
                    [ button [ class "button is-quiet", onClick (Discard job.path plan.id) ] [ text "Discard" ]
                    , button [ class "button", onClick (Install job.path plan.id) ] [ text "Install" ]
                    ]
                ]

        Installed report ->
            div []
                [ case report.failure of
                    Just why ->
                        p [ class "reason is-bad" ] [ text why ]

                    Nothing ->
                        text ""
                , div [ class "notes" ] (List.map note (afterwards report))
                , div [ class "job-actions" ]
                    [ button [ class "button is-quiet", onClick (Forget job.path) ] [ text "Clear" ] ]
                ]

        Refused why ->
            div []
                [ p [ class "reason is-bad" ] [ text why ]
                , div [ class "job-actions" ]
                    [ button [ class "button is-quiet", onClick (Forget job.path) ] [ text "Clear" ] ]
                ]


{-| The same three things the plan warned about, now that they have happened —
plus what had to be renamed aside, which is only knowable afterwards.
-}
afterwards : Upload.Report -> List String
afterwards report =
    List.filterMap identity
        [ if report.gameRunning then
            Just "Tarkov is running here — restart it to see the change"

          else
            Nothing
        , if report.restartRequired then
            Just "Restart the SPT server to activate this"

          else
            Nothing
        , case report.renamedAside of
            [] ->
                Nothing

            files ->
                Just
                    (Format.count (List.length files) "file"
                        ++ " was in use and the old copy was moved aside; it clears on the next start"
                    )
        , case report.unservedRoots of
            [] ->
                Nothing

            roots ->
                Just ("No sync path covers " ++ String.join ", " roots ++ " — clients will not receive it")
        ]


removable : Job -> Html Msg
removable job =
    div [ class "job-actions" ]
        [ button [ class "button is-quiet", onClick (Forget job.path) ] [ text "Remove" ] ]


note : String -> Html Msg
note message =
    p [ class "note" ] [ span [ class "note-mark" ] [ text "!" ], text message ]
