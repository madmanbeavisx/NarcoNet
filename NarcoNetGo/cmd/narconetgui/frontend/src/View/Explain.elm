module View.Explain exposing (clientSide, kind, serverSide, versions)

{-| Hover text.

Everything here describes what the server holds, not what this machine does.
A listed file may never have been synced here, so nothing may say what the game
loads — only what is on the other end, and which half of a mod it is.
-}

import Api exposing (Kind(..), Mod, Version)


{-| Both halves, for the list, where one cell stands for the pair.
-}
versions : Mod -> String
versions mod =
    case List.filterMap identity [ Maybe.map (half plugin) mod.clientVersion, Maybe.map (half serverMod) mod.serverVersion ] of
        [] ->
            "Nothing here states a version."

        lines ->
            String.join "\n" ("Your server has:" :: lines)


{-| One half, for a view that already shows the two apart.
-}
clientSide : Version -> String
clientSide version =
    "Your server has a " ++ half plugin version


serverSide : Version -> String
serverSide version =
    "Your server has a " ++ half serverMod version


{-| Which half a mod is, in a fragment rather than a sentence.
-}
kind : Kind -> String
kind value =
    case value of
        Client ->
            "A client plugin, for the game to load once synced."

        Server ->
            "A server mod, loaded by SPT itself."

        Mixed ->
            "A client plugin and a server mod, versioned apart."

        Unattributed ->
            "Served files belonging to no mod anything here could name."


plugin : String
plugin =
    "client plugin"


serverMod : String
serverMod =
    "server mod"


half : String -> Version -> String
half what version =
    case version.path of
        Just path ->
            what ++ " " ++ version.number ++ " — " ++ path

        -- A server too old to say where. Still worth the line.
        Nothing ->
            what ++ " " ++ version.number
