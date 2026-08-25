module Msg exposing (Msg(..))

{-| Everything that can happen. One type, so `Update` is a single case.
-}

import Api exposing (Local, Mod)
import Json.Decode as D
import Screen exposing (Screen)
import Upload


type Msg
    = Show Screen
    | SearchChanged String
    | ModsLoaded (Result String (List Mod))
    | VersionsLoaded Local
    | ServerResolved (Maybe String)
    | Reload
      -- Signing in
    | KeyChanged String
    | SignIn
    | SignOut
    | AuthChecked { signedIn : Bool, durable : Bool, reason : Maybe String }
      -- Archives
    | ChooseFiles
    | FilesPicked (List String)
    | UploadStaged String (Result String D.Value)
    | Install String String
    | UploadInstalled String (Result String D.Value)
    | Discard String String
    | Discarded String
    | Forget String
