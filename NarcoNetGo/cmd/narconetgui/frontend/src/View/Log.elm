module View.Log exposing (view)

{-| What a run said as it went.

Its own panel, opened from the rail. A transcript is worth keeping — a sync
that went wrong is read afterwards, and only the last line would survive a
status line — but it is not worth room on the page while the file list is the
thing being read.

-}

import Html exposing (Html, div, p, text)
import Html.Attributes exposing (class, classList)
import Model exposing (Model)
import Msg exposing (Msg)
import Sync


view : Model -> Html Msg
view model =
    div [ class "log" ]
        [ p [ class "log-title" ] [ text "Run log" ]
        , if List.isEmpty model.syncLog then
            p [ class "muted" ] [ text "Nothing yet. A sync says what it is doing here." ]

          else
            div [ class "log-lines" ] (List.map line model.syncLog)
        ]


line : Sync.Line -> Html Msg
line note =
    p
        [ class "sync-line"
        , classList
            [ ( "is-warn", note.level == "warn" )
            , ( "is-heading", note.level == "heading" )
            ]
        ]
        [ text note.text ]
