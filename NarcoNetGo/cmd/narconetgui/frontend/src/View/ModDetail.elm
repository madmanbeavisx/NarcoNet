module View.ModDetail exposing (view)

{-| One mod, with the whole window to itself.

Files are grouped by the root they sit under, which is where a mod spanning
both sides stops being a broken column and becomes two readable lists.

-}

import Api exposing (Mod, ModFile, Version)
import Html exposing (Html, button, div, h1, span, text)
import Html.Attributes exposing (class, title)
import Html.Events exposing (onClick)
import Model exposing (Model)
import Msg exposing (Msg(..))
import Screen exposing (Screen(..))
import View.Explain as Explain
import View.Format as Format


view : String -> Model -> Html Msg
view id model =
    case Model.modById id model of
        Nothing ->
            div [ class "empty" ]
                [ text "That mod is no longer in the list."
                , button [ class "button", onClick (Show Mods) ] [ text "Back" ]
                ]

        Just mod ->
            div [ class "detail" ]
                [ button [ class "back", onClick (Show Mods) ] [ text "‹ Mods" ]
                , heading mod
                , div [ class "groups" ] (List.map group (byRoot mod.files))
                ]


heading : Mod -> Html Msg
heading mod =
    div [ class "detail-head" ]
        [ h1 [] [ text mod.name ]
        , div [ class "detail-facts" ]
            [ span
                [ class ("badge badge-" ++ Api.kindLabel mod.kind)
                , title (Explain.kind mod.kind)
                ]
                [ text (Api.kindLabel mod.kind) ]
            , caveat mod
            , span [] [ text (Format.count (List.length mod.files) "file") ]
            , span [] [ text (Format.bytes mod.size) ]
            ]
        , div [ class "versions" ] (versions mod)
        ]


{-| Both halves, labelled, because they are versioned separately and only the
person reading can say whether a difference is a problem or two schemes. The
label says which side; hovering says which file, which is the part that
settles an argument.
-}
versions : Mod -> List (Html Msg)
versions mod =
    List.filterMap identity
        [ Maybe.map (labelled "client" Explain.clientSide) mod.clientVersion
        , Maybe.map (labelled "server" Explain.serverSide) mod.serverVersion
        ]


labelled : String -> (Version -> String) -> Version -> Html Msg
labelled side explain version =
    span [ class "version", title (explain version) ]
        [ span [ class "version-side" ] [ text side ]
        , span [ class "version-value" ] [ text version.number ]
        ]


caveat : Mod -> Html Msg
caveat mod =
    case Api.attributionLabel mod.attribution of
        Just label ->
            span [ class "badge badge-inferred" ] [ text label ]

        Nothing ->
            text ""


group : ( String, List ModFile ) -> Html Msg
group ( root, files ) =
    div [ class "group" ]
        [ div [ class "group-head" ]
            [ span [ class "group-root" ] [ text root ]
            , span [ class "group-count" ] [ text (Format.count (List.length files) "file") ]
            ]
        , div [ class "files" ] (List.map file files)
        ]


file : ModFile -> Html Msg
file entry =
    div [ class "file" ]
        [ span [ class "file-path" ] [ text entry.path ]
        , span [ class "file-size" ] [ text (Format.bytes entry.size) ]
        ]


{-| Grouped by the first two segments, which is what distinguishes the roots a
mod may occupy without splitting on every subdirectory.
-}
byRoot : List ModFile -> List ( String, List ModFile )
byRoot files =
    List.foldr collect [] files


collect : ModFile -> List ( String, List ModFile ) -> List ( String, List ModFile )
collect entry groups =
    let
        key : String
        key =
            rootOf entry.path
    in
    case groups of
        ( existing, members ) :: rest ->
            if existing == key then
                ( existing, entry :: members ) :: rest

            else
                ( key, [ entry ] ) :: groups

        [] ->
            [ ( key, [ entry ] ) ]


rootOf : String -> String
rootOf path =
    String.split "/" path |> List.take 2 |> String.join "/"
