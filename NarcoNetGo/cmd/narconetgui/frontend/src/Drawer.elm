module Drawer exposing (Drawer(..), label)

{-| What the side panel is showing, if anything. Its own module so `Model` and
`Msg` can both name it without one importing the other, as `Screen` is.

A panel rather than a section of the page: a run's commentary is worth keeping
and worth ignoring, and which of those it is changes minute to minute. Down the
page it was neither — always taking room, always the wrong size, and pushed
about by the file list above it.

-}


type Drawer
    = Closed
    | System


{-| What the rail button says it opens.
-}
label : Drawer -> String
label drawer =
    case drawer of
        Closed ->
            ""

        System ->
            "System"
