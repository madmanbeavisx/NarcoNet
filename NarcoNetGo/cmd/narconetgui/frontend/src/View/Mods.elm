module View.Mods exposing (view)

{-| The list. One row per mod, opening its own page rather than expanding in
place: a mod can hold hundreds of files, and a mod can span roots, so neither
an inline list nor a location column would survive contact.
-}

import Api exposing (Mod)
import Html exposing (Html, button, div, input, p, span, text)
import Html.Attributes exposing (class, classList, placeholder, title, value)
import Html.Events exposing (onClick, onInput)
import Model exposing (Model, Remote(..))
import Msg exposing (Msg(..))
import Screen exposing (Screen(..))
import View.Drift as Drift
import View.Explain as Explain
import View.Format as Format


view : Model -> Html Msg
view model =
    case model.mods of
        Loading ->
            div [ class "empty" ] [ text "Asking the server…" ]

        Failed reason ->
            div [ class "empty is-bad" ]
                [ p [] [ text "Could not read the mod list." ]
                , p [ class "reason" ] [ text reason ]
                , button [ class "button", onClick Reload ] [ text "Try again" ]
                ]

        Loaded mods ->
            div []
                [ toolbar model mods
                , if List.isEmpty (Model.visibleMods model) then
                    div [ class "empty" ] [ text "Nothing matches." ]

                  else
                    div [ class "rows" ] (List.map (row model.local) (Model.visibleMods model))
                ]


toolbar : Model -> List Mod -> Html Msg
toolbar model mods =
    div [ class "toolbar" ]
        [ input
            [ class "search"
            , placeholder "Search mods and files…"
            , value model.search
            , onInput SearchChanged
            ]
            []
        , span [ class "tally" ]
            [ text (Format.count (List.length mods) "mod")
            , text " · "
            , text (Format.bytes (List.sum (List.map .size mods)))
            ]
        ]


row : Api.Local -> Mod -> Html Msg
row local mod =
    button [ class "row", onClick (Show (ModDetail mod.id)) ]
        [ span [ class "row-name" ] [ text mod.name ]
        , version local mod
        , span
            [ class ("badge badge-" ++ Api.kindLabel mod.kind)
            , title (Explain.kind mod.kind)
            ]
            [ text (Api.kindLabel mod.kind) ]
        , caveat mod
        , span [ class "row-files" ] [ text (Format.count (List.length mod.files) "file") ]
        , span [ class "row-size" ] [ text (Format.bytes mod.size) ]
        , span [ class "row-chevron" ] [ text "›" ]
        ]


{-| The client's version leads, since that is the one players quote at each
other. Where the halves disagree the cell says so; where this machine's copy
disagrees with the server's, it leads with what is here.
-}
version : Api.Local -> Mod -> Html Msg
version local mod =
    let
        drift : Drift.State
        drift =
            Drift.of_ local mod

        split : Bool
        split =
            Maybe.map2 (\client server -> client.number /= server.number) mod.clientVersion mod.serverVersion
                |> Maybe.withDefault False

        stated : Maybe String
        stated =
            case ( mod.clientVersion, mod.serverVersion ) of
                ( Just client, Just server ) ->
                    Just
                        (if split then
                            client.number ++ " / " ++ server.number

                         else
                            client.number
                        )

                ( Just client, Nothing ) ->
                    Just client.number

                ( Nothing, Just server ) ->
                    Just server.number

                ( Nothing, Nothing ) ->
                    Nothing
    in
    span
        [ class "row-version"
        , classList
            [ ( "is-split", split )
            , ( "is-absent", stated == Nothing )
            , ( "is-drifted", drift /= Drift.Same && drift /= Drift.Unknown )
            ]
        , title (Explain.versions mod ++ appended (Drift.tooltip drift))
        ]
        [ text (Drift.shown drift (Maybe.withDefault "\u{2014}" stated)) ]


appended : String -> String
appended line =
    if String.isEmpty line then
        ""

    else
        "\n" ++ line


{-| Shown only when the grouping was worked out rather than known, so a list
that mixes the two cannot be read as one that does not.
-}
caveat : Mod -> Html Msg
caveat mod =
    case Api.attributionLabel mod.attribution of
        Just label ->
            span [ class "badge badge-inferred" ] [ text label ]

        Nothing ->
            -- An empty cell rather than no cell: the row is a grid, and a missing element moves
            -- everything after it.
            span [ class "badge badge-empty" ] [ text "-" ]
