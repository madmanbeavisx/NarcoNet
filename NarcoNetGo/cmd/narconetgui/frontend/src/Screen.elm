module Screen exposing (Screen(..), label)

{-| Which screen is showing. Its own module so `Model` and `Msg` can both name
it without one importing the other.
-}


type Screen
    = Mods
    | ModDetail String
    | Sync
    | Servers
    | Upload
    | Login


{-| What the tab says. A mod's own page is reached from the list rather than
from a tab, so it borrows the list's label.
-}
label : Screen -> String
label screen =
    case screen of
        Mods ->
            "Mods"

        ModDetail _ ->
            "Mods"

        Sync ->
            "Sync"

        Servers ->
            "Server"

        Upload ->
            "Upload"

        Login ->
            "Sign in"
