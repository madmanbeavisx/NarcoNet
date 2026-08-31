module Upload exposing
    ( Incompatible
    , Job
    , Plan
    , Preflight
    , Progress
    , Report
    , State(..)
    , decodePlan
    , decodePreflight
    , decodeProgress
    , decodeReport
    , next
    , queued
    , warnings
    )

{-| One archive on its way in, and the two shapes the server answers with.

Kept apart from `Api` because these belong to the admin half: a player who
never signs in never decodes any of it.

-}

import Json.Decode as D
import Json.Decode.Pipeline exposing (optional, required)


{-| Where an archive has got to. The order here is the order it moves through.
-}
type State
    = -- In line behind another archive, nothing started.
      Waiting
      -- Read here before a byte is sent, so a large archive is not spent finding out.
    | Inspecting
    | Sending
    | Staged Plan
    | Installing
    | Installed Report
    | Refused String


{-| How far one of the two long steps has got.
-}
type alias Progress =
    { path : String
    , phase : String
    , done : Int
    , total : Int
    }


decodeProgress : D.Decoder Progress
decodeProgress =
    D.succeed Progress
        |> required "path" D.string
        |> optional "phase" D.string ""
        |> optional "done" D.int 0
        |> optional "total" D.int 0


type alias Job =
    { path : String
    , name : String
    , state : State

    -- How far the step it is on has got, when that step is one worth watching.
    , progress : Maybe Progress
    }


type alias PlannedFile =
    { path : String
    , size : Int
    , replaces : Bool
    }


{-| What an archive would do, before it does any of it.
-}
type alias Plan =
    { id : String
    , bytes : Int
    , restartRequired : Bool
    , gameRunning : Bool
    , roots : List String
    , unservedRoots : List String
    , incompatible : List Incompatible
    , files : List PlannedFile
    }


{-| One assembly in the archive this server would refuse to load.

Reported rather than refused: staging a mod ahead of a server upgrade is a
reasonable thing to be doing, and the upload already asks before it writes
anything.

-}
type alias Incompatible =
    { path : String
    , reason : String
    }


{-| What installing it actually did. `failure` is present when it stopped part
way, which is not a transaction and is reported rather than hidden.
-}
type alias Report =
    { restartRequired : Bool
    , gameRunning : Bool
    , unservedRoots : List String
    , renamedAside : List String
    , installed : Int
    , failure : Maybe String
    }


queued : String -> Job
queued path =
    { path = path, name = basename path, state = Waiting, progress = Nothing }


{-| The archive to start next, or nothing while one is already on its way.

One at a time is the server's rule: it refuses a second upload while one is in
flight. A staged archive is not in flight — it is waiting on an answer — so the
queue moves past it and several can sit staged at once.

-}
next : List Job -> Maybe String
next jobs =
    if List.any (\job -> inFlight job.state) jobs then
        Nothing

    else
        List.filter (\job -> job.state == Waiting) jobs
            |> List.head
            |> Maybe.map .path


inFlight : State -> Bool
inFlight state =
    case state of
        Inspecting ->
            True

        Sending ->
            True

        Installing ->
            True

        Waiting ->
            False

        Staged _ ->
            False

        Installed _ ->
            False

        Refused _ ->
            False


basename : String -> String
basename path =
    String.split "/" path
        |> List.concatMap (String.split "\\")
        |> List.reverse
        |> List.head
        |> Maybe.withDefault path


decodePlan : D.Decoder Plan
decodePlan =
    D.succeed Plan
        |> required "Id" D.string
        |> required "Bytes" D.int
        |> required "RestartRequired" D.bool
        |> required "GameRunning" D.bool
        |> required "Roots" (D.list D.string)
        |> required "UnservedRoots" (D.list D.string)
        -- Optional: a server too old to check compatibility simply says nothing about it.
        |> optional "Incompatible" (D.list decodeIncompatible) []
        |> required "Files" (D.list decodePlannedFile)


decodeIncompatible : D.Decoder Incompatible
decodeIncompatible =
    D.succeed Incompatible
        |> required "Path" D.string
        |> optional "Reason" D.string ""


decodePlannedFile : D.Decoder PlannedFile
decodePlannedFile =
    D.succeed PlannedFile
        |> required "Path" D.string
        |> required "Size" D.int
        |> required "Replaces" D.bool


decodeReport : D.Decoder Report
decodeReport =
    D.succeed Report
        |> required "RestartRequired" D.bool
        |> required "GameRunning" D.bool
        |> required "UnservedRoots" (D.list D.string)
        |> required "RenamedAside" (D.list D.string)
        |> required "Files" (D.list D.value |> D.map List.length)
        |> optional "Failure" (D.nullable D.string) Nothing


{-| The things worth saying out loud about a plan, in the admin's terms.

Each is a real way an install looks like it did nothing: the game keeps its old
copy until restarted, a server mod needs SPT restarted, and files nothing syncs
reach no client at all.

-}
warnings : Plan -> List String
warnings plan =
    List.filterMap identity
        [ if plan.gameRunning then
            Just "Tarkov is running here — restart it to see the change"

          else
            Nothing
        , if plan.restartRequired then
            Just "Restart the SPT server to activate this"

          else
            Nothing
        , case plan.unservedRoots of
            [] ->
                Nothing

            roots ->
                Just ("No sync path covers " ++ String.join ", " roots ++ " — clients will not receive it")
        ]
        ++ List.map (\entry -> entry.path ++ " " ++ entry.reason) plan.incompatible


{-| What a local check of an archive found.

`checked` is false when nothing could be judged — the archive would not open
here, or the server would not say what SPT it runs. Neither is a verdict, and
the upload goes ahead so the server can answer for itself.

-}
type alias Preflight =
    { checked : Bool
    , incompatible : List Incompatible
    , refused : List Incompatible
    }


decodePreflight : D.Decoder Preflight
decodePreflight =
    D.succeed Preflight
        |> optional "checked" D.bool False
        |> optional "incompatible" (D.list decodeIncompatible) []
        -- Entries the server would refuse the whole archive over, which is a blunter failure than an
        -- assembly that would not load: nothing in it lands, whatever else it holds.
        |> optional "refused" (D.list decodeIncompatible) []
