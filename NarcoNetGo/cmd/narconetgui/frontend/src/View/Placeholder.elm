module View.Placeholder exposing (view)

{-| A screen that exists in the router before it exists in earnest, so the
tabs are honest about what is coming rather than dead.
-}

import Html exposing (Html, div, h1, p, text)
import Html.Attributes exposing (class)


view : String -> String -> Html msg
view title note =
    div [ class "empty" ]
        [ h1 [] [ text title ]
        , p [] [ text note ]
        ]
