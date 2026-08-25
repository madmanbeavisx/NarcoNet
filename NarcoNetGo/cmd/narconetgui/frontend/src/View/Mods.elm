module View.Mods exposing (view)

{-| The list. One row per mod, opening its own page rather than expanding in
place: a mod can hold hundreds of files, and a mod can span roots, so neither
an inline list nor a location column would survive contact.
-}

import Api exposing (Mod)
import Html exposing (Html, button, div, input, p, span, text)
import Html.Attributes exposing (class, placeholder, value)
import Html.Events exposing (onClick, onInput)
import Model exposing (Model, Remote(..))
import Msg exposing (Msg(..))
import Screen exposing (Screen(..))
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
                    div [ class "rows" ] (List.map row (Model.visibleMods model))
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


row : Mod -> Html Msg
row mod =
    button [ class "row", onClick (Show (ModDetail mod.id)) ]
        [ span [ class "row-name" ] [ text mod.name ]
        , version mod
        , span [ class ("badge badge-" ++ Api.kindLabel mod.kind) ] [ text (Api.kindLabel mod.kind) ]
        , caveat mod
        , span [ class "row-files" ] [ text (Format.count (List.length mod.files) "file") ]
        , span [ class "row-size" ] [ text (Format.bytes mod.size) ]
        , span [ class "row-chevron" ] [ text "›" ]
        ]


{-| The client's version leads, since that is the one players quote at each
other. Where the halves disagree the row says so and the mod's own page shows
both.
-}
version : Mod -> Html Msg
version mod =
    case ( mod.clientVersion, mod.serverVersion ) of
        ( Just client, Just server ) ->
            if client == server then
                span [ class "row-version" ] [ text client ]

            else
                span [ class "row-version is-split" ] [ text (client ++ " / " ++ server) ]

        ( Just client, Nothing ) ->
            span [ class "row-version" ] [ text client ]

        ( Nothing, Just server ) ->
            span [ class "row-version" ] [ text server ]

        ( Nothing, Nothing ) ->
            span [ class "row-version is-absent" ] [ text "—" ]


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
