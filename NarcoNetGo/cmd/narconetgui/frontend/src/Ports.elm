port module Ports exposing
    ( apply
    , chooseFiles
    , checkAuth
    , discard
    , fromGo
    , answerSync
    , chooseServer
    , loadMods
    , loadServers
    , makeShortcut
    , preflight
    , loadVersions
    , resolveServer
    , shortcutFor
    , loadSystem
    , startSync
    , signIn
    , signOut
    , upload
    )

{-| The bridge to Go.

One outbound port carrying a named request and one inbound port carrying a
named reply, rather than a port per call: adding a call then costs a name here
and a branch in `Incoming`, not a rebuild of the bridge.

-}

import Json.Encode as E


port toGo : E.Value -> Cmd msg


port fromGo : (E.Value -> msg) -> Sub msg


{-| Ask for the mod list. The answer arrives on `fromGo` tagged "mods".
-}
loadMods : Cmd msg
loadMods =
    request "mods"


{-| Ask what this machine has at each of these paths.

The paths come from the server's answer, which names the file each version was
read from — so nothing here has to work out which file holds a mod's version.
-}
loadVersions : List String -> Cmd msg
loadVersions paths =
    with "versions" [ ( "paths", E.list E.string paths ) ]


{-| Ask what both ends report about themselves, for the system panel.
-}
loadSystem : Cmd msg
loadSystem =
    request "system"


{-| Ask which servers this install could sync against, and which is settled.
-}
loadServers : Cmd msg
loadServers =
    request "servers"


chooseServer : String -> Cmd msg
chooseServer id =
    with "chooseServer" [ ( "id", E.string id ) ]


{-| What a launcher for this server would be called, without making one.
-}
shortcutFor : String -> Cmd msg
shortcutFor id =
    with "shortcutFor" [ ( "id", E.string id ) ]


makeShortcut : String -> Cmd msg
makeShortcut id =
    with "makeShortcut" [ ( "id", E.string id ) ]


{-| Start a run. It reports as it goes on the sync event, and the reply here
arrives only once it is over.
-}
startSync : Cmd msg
startSync =
    with "sync" [ ( "dryRun", E.bool False ) ]


{-| Answer the question a run stopped to ask: whether to go on, and whether to
take only what the server enforces.
-}
answerSync : Bool -> Bool -> Bool -> Cmd msg
answerSync proceed enforcedOnly keepDeleted =
    with "confirmSync"
        [ ( "proceed", E.bool proceed )
        , ( "enforcedOnly", E.bool enforcedOnly )
        , ( "keepDeleted", E.bool keepDeleted )
        ]


{-| Ask which server this install syncs against, so the window can say.
-}
resolveServer : Cmd msg
resolveServer =
    request "server"


{-| Try the key already held for this server, if there is one.
-}
checkAuth : Cmd msg
checkAuth =
    request "auth"


{-| Offer the key the admin just typed. The reply says whether the server took
it, and whether it will still be there next time.
-}
signIn : String -> Cmd msg
signIn key =
    with "signIn" [ ( "key", E.string key ) ]


signOut : Cmd msg
signOut =
    request "signOut"


{-| Open the native picker, for an admin who would rather not drag files.
-}
chooseFiles : Cmd msg
chooseFiles =
    request "chooseFiles"


{-| Check an archive against the server's SPT before sending it.

Tagged with its path like the upload itself, so an answer about one archive is
matched to it while others are still being looked at.

-}
preflight : String -> Cmd msg
preflight path =
    with "preflight" [ ( "path", E.string path ) ]


{-| Send one archive. Tagged with its path, because several are in flight and
the replies come back in whatever order the server finishes them.
-}
upload : String -> Cmd msg
upload path =
    with "upload" [ ( "path", E.string path ) ]


apply : String -> String -> Cmd msg
apply path id =
    with "apply" [ ( "path", E.string path ), ( "id", E.string id ) ]


discard : String -> String -> Cmd msg
discard path id =
    with "discard" [ ( "path", E.string path ), ( "id", E.string id ) ]


request : String -> Cmd msg
request name =
    with name []


with : String -> List ( String, E.Value ) -> Cmd msg
with name fields =
    toGo (E.object (( "request", E.string name ) :: fields))
