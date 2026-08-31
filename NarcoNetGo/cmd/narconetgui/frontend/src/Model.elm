module Model exposing (Auth(..), Model, Remote(..), Shortcut(..), init, modById, updateJob, visibleMods)

{-| The state, and the few questions the views ask of it.
-}

import Api exposing (Choice, Local, Mod, System)
import Dict
import Drawer exposing (Drawer)
import Screen exposing (Screen(..))
import Sync
import Upload exposing (Job)


{-| Something fetched from the server. Failure carries what went wrong, because
"could not load" without the reason is the thing people paste into a help
thread anyway.
-}
type Remote a
    = Loading
    | Loaded a
    | Failed String


{-| Whether this window may install anything. `Checking` is the moment at
start-up where a stored key is being tried, and is not the same as being
signed out — showing the sign-in form during it would flash it at everyone.
-}
type Auth
    = Checking
    | SignedOut (Maybe String)
    | SignedIn { durable : Bool }


{-| Whether a launcher for the server in use has been offered, made, or is not
worth offering.
-}
type Shortcut
    = NoOffer
    | Offered { question : String, noun : String, use : String }
    | Made String
    | NotMade String


type alias Model =
    { screen : Screen
    , mods : Remote (List Mod)
    , local : Local
    , servers : Choice
    , system : Maybe System
    , shortcut : Shortcut
    , sync : Sync.State
    , plan : Maybe Sync.Plan
    , syncLog : List Sync.Line
    , syncFacts : List Sync.Fact
    , drawer : Drawer
    , menu : Bool
    , keepDeleted : Bool
    , search : String
    , server : Maybe String
    , auth : Auth
    , key : String
    , jobs : List Job

    -- What the server serves, as BepInEx resolves it. Kept beside the mod list rather than in it:
    -- one mod folder can hold several plugins.
    , plugins : List Api.Plugin
    }


init : Model
init =
    { screen = Mods
    , mods = Loading
    , local = { found = False, versions = Dict.empty }
    , servers = { installFound = False, root = "", servers = [], chosen = "", pinned = False, reason = "" }
    , system = Nothing
    , shortcut = NoOffer
    , sync = Sync.Idle
    , plan = Nothing
    , syncLog = []
    , syncFacts = []
    , drawer = Drawer.Closed
    , menu = False
    , keepDeleted = False
    , search = ""
    , server = Nothing
    , auth = Checking
    , key = ""
    , jobs = []
    , plugins = []
    }


{-| Replace one job in the queue, matched on the path it came in under —
several archives are in flight at once and replies arrive in any order.
-}
updateJob : String -> (Job -> Job) -> Model -> Model
updateJob path change model =
    { model
        | jobs =
            List.map
                (\job ->
                    if job.path == path then
                        change job

                    else
                        job
                )
                model.jobs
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
