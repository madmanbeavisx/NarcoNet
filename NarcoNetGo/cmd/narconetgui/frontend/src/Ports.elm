port module Ports exposing
    ( apply
    , chooseFiles
    , checkAuth
    , discard
    , fromGo
    , loadMods
    , loadVersions
    , resolveServer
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
