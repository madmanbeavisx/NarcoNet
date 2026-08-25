module View.Servers exposing (view)

{-| Which server this window is looking at.

Asked only where nothing else has settled it. A flag, the config file, or the
launcher's own record of what was last played all answer it without a question,
which is the common case and the one a per-server shortcut creates.

-}

import Api exposing (Candidate, Choice)
import Html exposing (Html, button, div, p, span, text)
import Html.Attributes exposing (class, classList)
import Html.Events exposing (onClick)
import Model exposing (Model)
import Msg exposing (Msg(..))


view : Model -> Html Msg
view model =
    div [ class "servers" ]
        [ heading model.servers
        , div [ class "server-list" ] (List.map (row model.servers) model.servers.servers)
        , offer model
        ]


heading : Choice -> Html Msg
heading choice =
    if choice.pinned then
        div []
            [ p [ class "confirm-title" ] [ text "This window was started for one server" ]
            , p [ class "muted" ]
                [ text "That is what the shortcut you used says, so it is not offered as a choice here." ]
            ]

    else if String.isEmpty choice.chosen then
        div []
            [ p [ class "confirm-title" ] [ text "Which server?" ]
            , p [ class "muted" ] [ text choice.reason ]
            ]

    else
        div [] [ p [ class "confirm-title" ] [ text "Which server?" ] ]


row : Choice -> Candidate -> Html Msg
row choice server =
    button
        [ class "server-row"
        , classList [ ( "is-current", server.id == choice.chosen ) ]
        , onClick (ChooseServer server.id)
        ]
        [ span [ class "server-name" ] [ text server.label ]
        , if server.id == choice.chosen then
            span [ class "badge" ] [ text "in use" ]

          else
            text ""
        ]


{-| A launcher for the server in use, rather than a saved default.

One executable serves every server, and which one you meant stays visible in
the thing you clicked. A default saved here would pin the install to one server
and quietly stop asking, which is hard to undo if you do not know it happened.

-}
offer : Model -> Html Msg
offer model =
    case ( model.shortcut, String.isEmpty model.servers.chosen || model.servers.pinned ) of
        ( _, True ) ->
            text ""

        ( Model.Made path, _ ) ->
            div [ class "shortcut" ] [ p [] [ text ("Created " ++ path) ] ]

        ( Model.NotMade reason, _ ) ->
            div [ class "shortcut" ] [ p [ class "reason is-bad" ] [ text reason ] ]

        ( Model.Offered say, _ ) ->
            div [ class "shortcut" ]
                [ p [] [ text ("NarcoNet can use every server — " ++ say.noun ++ " is how you pick one without being asked.") ]
                , p [ class "muted" ] [ text say.use ]
                , div [ class "sync-actions" ]
                    [ button [ class "button is-quiet", onClick DismissShortcut ] [ text "Not now" ]
                    , button [ class "button", onClick MakeShortcut ] [ text say.question ]
                    ]
                ]

        ( Model.NoOffer, _ ) ->
            text ""
