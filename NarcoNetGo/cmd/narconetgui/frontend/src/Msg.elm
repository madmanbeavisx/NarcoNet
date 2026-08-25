module Msg exposing (Msg(..))

{-| Everything that can happen. One type, so `Update` is a single case.
-}

import Api exposing (Mod)
import Screen exposing (Screen)


type Msg
    = Show Screen
    | SearchChanged String
    | ModsLoaded (Result String (List Mod))
    | ServerResolved (Maybe String)
    | Reload
