module View.Login exposing (view)

{-| The key goes here, when there is not one already.

Shown only after a stored key has been tried and refused, so an admin who has
signed in before never sees it.

-}

import Html exposing (Html, button, div, form, h1, input, p, text)
import Html.Attributes exposing (class, placeholder, type_, value)
import Html.Events exposing (onClick, onInput, onSubmit)
import Model exposing (Auth(..), Model)
import Msg exposing (Msg(..))


view : Model -> Html Msg
view model =
    case model.auth of
        Checking ->
            div [ class "empty" ] [ text "Checking the key…" ]

        SignedIn state ->
            signedIn state.durable

        SignedOut reason ->
            signIn model reason


signIn : Model -> Maybe String -> Html Msg
signIn model reason =
    form [ class "signin", onSubmit SignIn ]
        [ h1 [] [ text "Sign in to install mods" ]
        , p [ class "muted" ]
            [ text "The server printed a key the first time uploads were enabled, and saved it to "
            , Html.code [] [ text "data/upload-key.txt" ]
            , text " beside its config."
            ]
        , input
            [ class "search"
            , type_ "password"
            , placeholder "Upload key"
            , value model.key
            , onInput KeyChanged
            ]
            []
        , case reason of
            Just why ->
                p [ class "reason is-bad" ] [ text why ]

            Nothing ->
                text ""
        , button [ class "button", type_ "submit" ] [ text "Sign in" ]
        ]


signedIn : Bool -> Html Msg
signedIn durable =
    div [ class "signin" ]
        [ h1 [] [ text "Signed in" ]
        , if durable then
            p [ class "muted" ] [ text "The key is in this machine's credential store." ]

          else
            -- Said plainly rather than written to a file, which is the thing keeping it out of one
            -- was for.
            p [ class "reason" ]
                [ text "No credential store answered here, so the key is held for this session only "
                , text "and will be asked for again next time."
                ]
        , button [ class "button", onClick SignOut ] [ text "Sign out" ]
        ]
