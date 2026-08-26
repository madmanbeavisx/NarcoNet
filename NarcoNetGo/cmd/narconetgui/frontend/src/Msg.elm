module Msg exposing (Msg(..))

{-| Everything that can happen. One type, so `Update` is a single case.
-}

import Api exposing (Choice, Local, Mod, System)
import Drawer exposing (Drawer)
import Json.Decode as D
import Screen exposing (Screen)
import Sync
import Upload


type Msg
    = Show Screen
    | SearchChanged String
    | ModsLoaded (Result String (List Mod))
    | VersionsLoaded Local
    | ServerResolved (Maybe String)
      -- Which server
    | SystemLoaded System
    | ServersLoaded Choice
    | ReloadServers
    | ChooseServer String
    | MakeShortcut
    | ShortcutOffered { question : String, noun : String, use : String }
    | ShortcutMade (Result String String)
    | DismissShortcut
      -- Syncing
    | StartSync
    | SyncEvent Sync.Event
    | AnswerSync Bool Bool
    | KeepDeletedChanged Bool
    | SyncFinished (Result String ())
    | ClearSync
    | ToggleDrawer Drawer
    | ToggleMenu
      -- Going somewhere from the menu, as against toggling a panel from the rail. The menu is a list
      -- of destinations: picking one arrives at it, whatever was showing before.
    | GoToScreen Screen
    | GoToPanel Drawer
    | Reload
      -- Signing in
    | KeyChanged String
    | SignIn
    | SignOut
    | AuthChecked { signedIn : Bool, durable : Bool, reason : Maybe String }
      -- Archives
    | ChooseFiles
    | FilesPicked (List String)
    | UploadProgressed Upload.Progress
    | Preflighted String (Result String D.Value)
    | UploadStaged String (Result String D.Value)
    | Install String String
    | UploadInstalled String (Result String D.Value)
    | Discard String String
    | Discarded String
    | Forget String
