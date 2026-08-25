module View.Drift exposing (State(..), of_, shown, tooltip)

{-| This machine's copy against the server's.

Only ever shown when the two disagree. A list that annotated every row with
"in sync" would be mostly noise, and the rows worth finding are the handful
that are not.
-}

import Api exposing (Local, Mod, Version)


{-| What is worth saying about a mod's local copy, if anything.
-}
type State
    = -- No install here, so nothing to compare against and nothing claimed.
      Unknown
    | Same
    | Differs { local : String, server : String }
      -- The server has it and this machine does not. Only ever said where an
      -- install was found, since otherwise every mod would look missing.
    | Absent


{-| The client half if there is one, else the server half.

One state per row rather than one per half: the row has a single version cell,
and a mod whose halves drift differently is rare enough to leave to its own
page.
-}
of_ : Local -> Mod -> State
of_ local mod =
    case pick mod of
        Nothing ->
            Unknown

        Just version ->
            if not local.found then
                Unknown

            else
                case Api.localVersion local (Just version) of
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
        Unknown ->
            ""

        Same ->
            "You have the same."

        Differs { local } ->
            "You have " ++ local ++ "."

        Absent ->
            "You do not have this."
