module Upload exposing
    ( Job
    , Plan
    , Report
    , State(..)
    , decodePlan
    , decodeReport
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
    = Sending
    | Staged Plan
    | Installing
    | Installed Report
    | Refused String


type alias Job =
    { path : String
    , name : String
    , state : State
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
    , files : List PlannedFile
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
    { path = path, name = basename path, state = Sending }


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
        |> required "Files" (D.list decodePlannedFile)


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
