module Upload exposing
    ( Incompatible
    , Job
    , Plan
    , Preflight
    , Progress
    , Provided
    , Report
    , Required
    , State(..)
    , Step(..)
    , decodePlan
    , decodePreflight
    , decodeProgress
    , decodeReport
    , next
    , queued
    , unmet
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
      -- Read, and waiting its turn on the wire.
    | Checked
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

    -- What reading it here found. `read` is false until it has been read through, and nothing may
    -- be concluded absent from an archive only partly seen.
    , read : Bool
    , provides : List Provided
    , requires : List Required
    }


{-| A plugin something would install, by the GUID a dependent names it with.
-}
type alias Provided =
    { guid : String
    , version : String
    , path : String
    }


{-| A plugin something needs loaded before it.
-}
type alias Required =
    { guid : String
    , minimum : String
    , hard : Bool
    , path : String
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
    { path = path
    , name = basename path
    , state = Waiting
    , progress = Nothing
    , read = False
    , provides = []
    , requires = []
    }


{-| What to do next with the queue.
-}
type Step
    = Read String
    | Send String


{-| The archive to get on with, or nothing while one is already occupied.

Everything is read before anything is sent. Reading is local and sending is not,
so the order costs nothing — and it means no archive can be answered before the
rest of the drop has said what it holds, which is what makes a dependency one of
them provides visible rather than reported missing.

One at a time on the wire is the server's rule: it refuses a second upload while
one is in flight. A staged archive is not in flight — it is waiting on an answer
— so the queue moves past it and several can sit staged at once.

-}
next : List Job -> Maybe Step
next jobs =
    if List.any (\job -> inFlight job.state) jobs then
        Nothing

    else
        case firstAt Waiting jobs of
            Just path ->
                Just (Read path)

            Nothing ->
                Maybe.map Send (firstAt Checked jobs)


firstAt : State -> List Job -> Maybe String
firstAt wanted jobs =
    List.filter (\job -> job.state == wanted) jobs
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

        Checked ->
            False

        Staged _ ->
            False

        Installed _ ->
            False

        Refused _ ->
            False


{-| The hard dependencies of one archive that nothing would provide.

Three things can satisfy one: a plugin the server already serves, one another
archive in the same drop would install, or one of the plugins every client has
whatever the server serves — SPT's own modules and NarcoNet's, which are
filtered out before they ever reach here.

Nothing is reported while any archive in the queue is still unread. One of them
may hold exactly what this is asking for, and a warning that retracts itself a
moment later is worse than one that waits.

-}
unmet : List Provided -> List Job -> Job -> List Required
unmet installed jobs job =
    let
        -- A refused archive is not going to be installed, so it promises nothing.
        promised : List Provided
        promised =
            List.concatMap .provides (List.filter (\one -> not (isRefused one.state)) jobs)

        providers : List Provided
        providers =
            installed ++ promised
    in
    if not (List.all .read jobs) then
        []

    else
        List.filter (\needed -> needed.hard && not (provided providers needed)) job.requires


isRefused : State -> Bool
isRefused state =
    case state of
        Refused _ ->
            True

        _ ->
            False


provided : List Provided -> Required -> Bool
provided providers needed =
    List.any
        (\one -> sameGuid one.guid needed.guid && meets one.version needed.minimum)
        providers


{-| Nothing normalises the casing a mod author writes, so neither does this.
-}
sameGuid : String -> String -> Bool
sameGuid one other =
    String.toLower one == String.toLower other


{-| Whether a version clears the floor a dependency states.

BepInEx reads both as dotted numbers. A version either side states in some other
shape is not evidence of anything, so it clears.

-}
meets : String -> String -> Bool
meets version minimum =
    case ( numbers version, numbers minimum ) of
        ( Just have, Just want ) ->
            atLeast have want

        _ ->
            True


numbers : String -> Maybe (List Int)
numbers value =
    if String.isEmpty value then
        Nothing

    else
        String.split "." value
            |> List.foldr
                (\part rest -> Maybe.map2 (::) (String.toInt part) rest)
                (Just [])


atLeast : List Int -> List Int -> Bool
atLeast have want =
    case ( have, want ) of
        ( [], [] ) ->
            True

        ( [], _ ) ->
            atLeast [ 0 ] want

        ( _, [] ) ->
            atLeast have [ 0 ]

        ( first :: restHave, other :: restWant ) ->
            if first /= other then
                first > other

            else
                atLeast restHave restWant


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

    -- Whether the archive was read through. What it declares is readable even when there was no SPT
    -- version to judge it against, so this is not `checked`.
    , read : Bool
    , provides : List Provided
    , requires : List Required
    }


decodePreflight : D.Decoder Preflight
decodePreflight =
    D.succeed Preflight
        |> optional "checked" D.bool False
        |> optional "incompatible" (D.list decodeIncompatible) []
        -- Entries the server would refuse the whole archive over, which is a blunter failure than an
        -- assembly that would not load: nothing in it lands, whatever else it holds.
        |> optional "refused" (D.list decodeIncompatible) []
        |> optional "read" D.bool False
        |> optional "provides" (D.list decodeProvided) []
        |> optional "requires" (D.list decodeRequired) []


decodeProvided : D.Decoder Provided
decodeProvided =
    D.succeed Provided
        |> required "guid" D.string
        |> required "version" D.string
        |> required "path" D.string


decodeRequired : D.Decoder Required
decodeRequired =
    D.succeed Required
        |> required "guid" D.string
        |> optional "minimum" D.string ""
        |> optional "hard" D.bool True
        |> required "path" D.string
