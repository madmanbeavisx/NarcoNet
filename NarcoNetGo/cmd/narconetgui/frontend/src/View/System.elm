module View.System exposing (view)

{-| What both ends are, and what the last run did.

Opened from the rail rather than taking room on the page: it answers questions
that come up now and then — which SPT is that server, where does it let an
upload write, what did the last sync actually do — and none that come up while
reading a file list.

The server's half is what the server reports about itself. The checks an upload
goes through are made against exactly these values, so showing anything worked
out at this end instead would be showing a second opinion.

-}

import Api exposing (System)
import Html exposing (Html, div, p, span, text)
import Html.Attributes exposing (class, classList)
import Model exposing (Model)
import Msg exposing (Msg)
import Sync


view : Model -> Html Msg
view model =
    div [ class "system" ]
        [ section "This machine" (thisEnd model)
        , section "Server" (thatEnd model)
        , section "Last sync" (lastSync model)
        , section "Run log" (log model)
        ]


section : String -> List (Html Msg) -> Html Msg
section title rows =
    if List.isEmpty rows then
        text ""

    else
        div [ class "system-section" ]
            (p [ class "system-title" ] [ text title ] :: rows)


{-| A label and a value, or nothing at all when there is no value.

Nothing rather than "unknown": a row that says nothing is noise, and a blank
where a reader expected a number invites them to wonder which of the two it is.

-}
row : String -> String -> Maybe (Html Msg)
row label value =
    if String.isEmpty (String.trim value) then
        Nothing

    else
        Just
            (div [ class "fact" ]
                [ span [ class "fact-label" ] [ text label ]
                , span [ class "fact-value" ] [ text value ]
                ]
            )


thisEnd : Model -> List (Html Msg)
thisEnd model =
    case model.system of
        Nothing ->
            []

        Just system ->
            List.filterMap identity
                [ row "version" system.clientVersion
                , row "install"
                    (if system.installFound then
                        system.installRoot

                     else
                        "none here"
                    )
                ]


thatEnd : Model -> List (Html Msg)
thatEnd model =
    case model.system of
        Nothing ->
            []

        Just system ->
            List.filterMap identity
                [ row "address" system.server
                , row "narconet" system.modVersion
                , row "spt" system.sptVersion
                , row "paths" (casing system.pathCasing)
                , row "uploads to" (String.join ", " system.uploadRoots)
                , row "problem" system.reason
                ]


{-| Said in terms of what it means for an upload, not in terms of a filesystem.
-}
casing : String -> String
casing reported =
    case reported of
        "sensitive" ->
            "case-sensitive — folder names must match exactly"

        "insensitive" ->
            "case-insensitive"

        _ ->
            ""


lastSync : Model -> List (Html Msg)
lastSync model =
    case model.sync of
        Sync.Done result ->
            List.filterMap identity
                [ row "downloaded" (String.fromInt result.downloaded)
                , row "deleted" (String.fromInt result.deleted)
                , if List.isEmpty result.failed then
                    Nothing

                  else
                    row "failed" (String.fromInt (List.length result.failed))
                ]

        Sync.InStep ->
            List.filterMap identity [ row "state" "in step with the server" ]

        _ ->
            []


log : Model -> List (Html Msg)
log model =
    if List.isEmpty model.syncLog then
        []

    else
        [ div [ class "log-lines" ] (List.map line model.syncLog) ]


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
