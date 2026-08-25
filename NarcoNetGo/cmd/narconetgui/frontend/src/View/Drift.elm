module View.Drift exposing (State(..), notable, of_, shown, tooltip)

{-| This machine's copy against the server's.

Three ways of not knowing, kept apart, because they read as the same "no" and
are not: no install here, no file to look at, and a file that is simply not
there. Only the last is anything the reader did or did not do.
-}

import Api exposing (Local, Mod, Version)
import Dict


{-| What is worth saying about a mod's local copy, if anything.
-}
type State
    = -- Not running inside a game install, so there is nothing here to compare
      -- against and nothing is claimed about it.
      NoInstall
    | -- The server did not say which file it read its version from, so nothing
      -- was looked up. An older server does this.
      Unchecked
    | Same
    | Differs { local : String, server : String }
      -- An install was found and the file is not in it.
    | Absent


{-| The client half if there is one, else the server half.

One state per row rather than one per half: the row has a single version cell,
and a mod whose halves drift differently is rare enough to leave to its page.
-}
of_ : Local -> Mod -> State
of_ local mod =
    case pick mod of
        Nothing ->
            Unchecked

        Just version ->
            if not local.found then
                NoInstall

            else
                lookUp local version


lookUp : Local -> Version -> State
lookUp local version =
    case version.path of
        Nothing ->
            Unchecked

        Just at ->
            case Dict.get at local.versions of
                Nothing ->
                    Absent

                Just here ->
                    if here == version.number then
                        Same

                    else
                        Differs { local = here, server = version.number }


pick : Mod -> Maybe Version
pick mod =
    case mod.clientVersion of
        Just client ->
            Just client

        Nothing ->
            mod.serverVersion


{-| Whether the row should be marked. Only a real difference is: a row that
could not be checked has nothing wrong with it.
-}
notable : State -> Bool
notable state =
    case state of
        Differs _ ->
            True

        Absent ->
            True

        _ ->
            False


{-| What the version cell reads, given what the server said.
-}
shown : State -> String -> String
shown state server =
    case state of
        Differs { local } ->
            local ++ " → " ++ server

        _ ->
            server


{-| The line appended to the hover text. Empty when there is nothing to add,
so a caller can join it without testing.
-}
tooltip : State -> String
tooltip state =
    case state of
        Unchecked ->
            ""

        NoInstall ->
            "No game data here"

        Same ->
            "Local files: same"

        Differs { local } ->
            "Local files: " ++ local

        Absent ->
            "Local files: none"
