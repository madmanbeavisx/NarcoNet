module View exposing (view)

{-| The chrome, and which screen sits inside it. Each screen draws itself in
its own module under `View/`.
-}

import Html exposing (Html, button, div, header, span, text)
import Html.Attributes exposing (class, classList, title)
import Html.Events exposing (onClick)
import Drawer exposing (Drawer(..))
import Model exposing (Model)
import Msg exposing (Msg(..))
import Screen exposing (Screen(..))
import View.ModDetail
import View.Mods
import View.Login
import View.Servers
import View.System
import View.Sync
import View.Upload


view : Model -> Html Msg
view model =
    div [ class "app" ]
        [ chrome model

        -- The screen, whatever the side panel is showing, and the rail that opens it. A row, so the
        -- panel takes width from the screen rather than pushing the page down.
        , div [ class "workspace" ]
            [ div [ class "screen" ] [ screen model ]
            , drawer model
            , rail model
            ]
        ]


drawer : Model -> Html Msg
drawer model =
    case model.drawer of
        Closed ->
            text ""

        System ->
            div [ class "drawer" ] [ View.System.view model ]


{-| One button per panel, down the right edge.

Lit when its panel is open, so which one is showing is visible without reading
anything, and the arrow turns to point the way the next press will send it.

-}
rail : Model -> Html Msg
rail model =
    div [ class "rail" ] [ railButton model System "▤" ]


railButton : Model -> Drawer -> String -> Html Msg
railButton model target icon =
    let
        open : Bool
        open =
            model.drawer == target
    in
    button
        [ class "rail-button"
        , classList [ ( "is-open", open ) ]
        , title (Drawer.label target)
        , onClick (ToggleDrawer target)
        ]
        [ span [ class "rail-icon" ] [ text icon ]
        , span [ class "rail-arrow" ]
            [ text
                (if open then
                    "›"

                 else
                    "‹"
                )
            ]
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
