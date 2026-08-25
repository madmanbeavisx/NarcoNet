port module Ports exposing (fromGo, loadMods, resolveServer)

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


{-| Ask which server this install syncs against, so the window can say.
-}
resolveServer : Cmd msg
resolveServer =
    request "server"


request : String -> Cmd msg
request name =
    toGo (E.object [ ( "request", E.string name ) ])
