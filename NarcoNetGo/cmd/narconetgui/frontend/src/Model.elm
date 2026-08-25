module Model exposing (Model, Remote(..), init, modById, visibleMods)

{-| The state, and the few questions the views ask of it.
-}

import Api exposing (Mod)
import Screen exposing (Screen(..))


{-| Something fetched from the server. Failure carries what went wrong, because
"could not load" without the reason is the thing people paste into a help
thread anyway.
-}
type Remote a
    = Loading
    | Loaded a
    | Failed String


type alias Model =
    { screen : Screen
    , mods : Remote (List Mod)
    , search : String
    , server : Maybe String
    }


init : Model
init =
    { screen = Mods
    , mods = Loading
    , search = ""
    , server = Nothing
    }


{-| The mods matching the search box, by name or by any file in them — looking
up which mod owns a file is half of why anyone opens this.
-}
visibleMods : Model -> List Mod
visibleMods model =
    case model.mods of
        Loaded mods ->
            if String.isEmpty (String.trim model.search) then
                mods

            else
                List.filter (matches (String.toLower model.search)) mods

        _ ->
            []


matches : String -> Mod -> Bool
matches needle mod =
    String.contains needle (String.toLower mod.name)
        || List.any (\file -> String.contains needle (String.toLower file.path)) mod.files


modById : String -> Model -> Maybe Mod
modById wanted model =
    case model.mods of
        Loaded mods ->
            List.filter (\mod -> mod.id == wanted) mods |> List.head

        _ ->
            Nothing
