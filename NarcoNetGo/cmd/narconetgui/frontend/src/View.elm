module View exposing (view)

{-| The chrome, and which screen sits inside it. Each screen draws itself in
its own module under `View/`.
-}

import Html exposing (Html, button, div, header, span, text)
import Html.Attributes exposing (class, classList)
import Html.Events exposing (onClick)
import Model exposing (Model)
import Msg exposing (Msg(..))
import Screen exposing (Screen(..))
import View.ModDetail
import View.Mods
import View.Login
import View.Servers
import View.Sync
import View.Upload


view : Model -> Html Msg
view model =
    div [ class "app" ]
        [ chrome model
        , div [ class "screen" ] [ screen model ]
        ]


chrome : Model -> Html Msg
chrome model =
    header [ class "chrome" ]
        [ div [ class "chrome-top" ]
            [ span [ class "brand" ] [ text "NarcoNet" ]
            , Html.button
                [ class "server"
                , onClick (Show Servers)
                , Html.Attributes.title "Which server this window is looking at"
                ]
                [ text (Maybe.withDefault "no server" model.server) ]
            ]
        , div [ class "tabs" ] (List.map (tab model.screen) [ Mods, Sync, Upload ])
        ]


{-| A mod's own page is reached from the list, so it keeps the list's tab lit
rather than lighting none.
-}
tab : Screen -> Screen -> Html Msg
tab current target =
    button
        [ class "tab"
        , classList [ ( "is-current", Screen.label current == Screen.label target ) ]
        , onClick (Show target)
        ]
        [ text (Screen.label target) ]


screen : Model -> Html Msg
screen model =
    case model.screen of
        Mods ->
            View.Mods.view model

        ModDetail id ->
            View.ModDetail.view id model

        Sync ->
            View.Sync.view model

        Servers ->
            View.Servers.view model

        Upload ->
            View.Upload.view model

        Login ->
            View.Login.view model
