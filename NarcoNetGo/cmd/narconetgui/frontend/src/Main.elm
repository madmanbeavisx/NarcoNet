module Main exposing (main)

{-| Wiring only. The concerns live in their own modules:

  - `Ports` talks to Go
  - `Api` mirrors the server's wire types
  - `Incoming` decodes the inbound envelope
  - `Model` holds the state, `Update` changes it, `View` renders it

-}

import Browser
import Incoming
import Model exposing (Model)
import Msg exposing (Msg(..))
import Ports
import Update
import View


main : Program () Model Msg
main =
    Browser.element
        { init = \_ -> ( Model.init, Cmd.batch [ Ports.loadMods, Ports.resolveServer, Ports.checkAuth ] )
        , update = Update.update
        , view = View.view
        , subscriptions = \_ -> Ports.fromGo Incoming.decode
        }
