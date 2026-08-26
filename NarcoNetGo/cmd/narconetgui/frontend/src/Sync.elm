module Sync exposing
    ( Change
    , Event(..)
    , Fact
    , Failure
    , Kind(..)
    , Line
    , Plan
    , Progress
    , Result
    , State(..)
    , canSkip
    , mark
    , decodeEvent
    , keepDeletedOffered
    , summary
    )

{-| A sync run, as it arrives.

The window drives `runner.Run` — the same one the console client drives — so
everything here is a commentary on work already happening elsewhere, not a
decision about it. The one decision is the confirm, and that is the in-game
client's question rather than a new one.

-}

import Json.Decode as D
import Json.Decode.Pipeline exposing (optional, required)


{-| One thing a run had to say.
-}
type Event
    = Said Line
    | Stated Fact
    | Planned Plan
    | Asking
    | Progressed Progress
    | Finished Result


{-| A standing truth about the run: which install, which server, which settings
file. Not something that happened, so it belongs in a panel of its own rather
than in the commentary, where it scrolls away under the file list.
-}
type alias Fact =
    { label : String
    , value : String
    }


type alias Line =
    { level : String
    , text : String
    , paths : List String
    }


{-| What the run intends, split the way the in-game client splits it.

Required changes are on paths the server pins, and happen whichever way the
question is answered. Optional ones are what SKIP UPDATE declines.

-}
type alias Plan =
    { downloads : Int
    , deletions : Int
    , optional : List Change
    , required : List Change
    , hasRemovals : Bool
    }


{-| One file, and what is about to happen to it.

The kind travels with the path because a column of bare paths reads as one
undifferentiated pile — what someone wants to know first is whether a line is
arriving, changing or going away.

-}
type alias Change =
    { path : String
    , kind : Kind
    }


type Kind
    = Added
    | Updated
    | Removed


{-| The one character in front of a path. Borrowed from every diff anyone has
already read.
-}
mark : Kind -> String
mark kind =
    case kind of
        Added ->
            "+"

        Updated ->
            "M"

        Removed ->
            "-"


type alias Progress =
    { action : String
    , path : String
    , done : Int
    , total : Int
    }


type alias Result =
    { downloaded : Int
    , deleted : Int
    , dirsMade : Int
    , kept : List String
    , problems : List String
    , failed : List Failure
    }


{-| One file a run could not do what it intended to.
-}
type alias Failure =
    { path : String
    , action : String
    , reason : String
    }


{-| Where a run has got to.
-}
type State
    = Idle
    | Running
    | Confirming Plan
    | Applying Progress
    | Done Result
      -- A comparison ran and found nothing to do. The only claim of being in step that is worth
      -- anything, because it is the one a comparison actually made.
    | InStep
    | Stopped String


{-| Whether SKIP UPDATE is worth offering.

The in-game client hides it when everything is enforced, because there is then
nothing it could decline — pressing it would do exactly what CONTINUE does,
under a name that says the opposite.

-}
canSkip : Plan -> Bool
canSkip plan =
    not (List.isEmpty plan.optional)


{-| "Keep deleted files" only means something when something would be deleted.
-}
keepDeletedOffered : Plan -> Bool
keepDeletedOffered plan =
    plan.hasRemovals


summary : Plan -> String
summary plan =
    String.join " · "
        (List.filterMap identity
            [ count plan.downloads "to download"
            , count plan.deletions "to delete"
            ]
        )


count : Int -> String -> Maybe String
count number label =
    if number == 0 then
        Nothing

    else
        Just (String.fromInt number ++ " " ++ label)


decodeEvent : D.Decoder Event
decodeEvent =
    D.field "kind" D.string |> D.andThen byKind


byKind : String -> D.Decoder Event
byKind kind =
    case kind of
        "plan" ->
            D.map Planned decodePlan

        "fact" ->
            D.map Stated decodeFact

        "confirm" ->
            D.succeed Asking

        "progress" ->
            D.map Progressed decodeProgress

        "result" ->
            D.map Finished decodeResult

        _ ->
            D.map Said decodeLine


decodeLine : D.Decoder Line
decodeLine =
    D.succeed Line
        |> optional "level" D.string "detail"
        |> optional "text" D.string ""
        |> optional "paths" (D.list D.string) []


decodePlan : D.Decoder Plan
decodePlan =
    D.succeed Plan
        |> optional "downloads" D.int 0
        |> optional "deletions" D.int 0
        |> optional "optional" (D.list decodeChange) []
        |> optional "required" (D.list decodeChange) []
        |> optional "hasRemovals" D.bool False


decodeFact : D.Decoder Fact
decodeFact =
    D.succeed Fact
        |> optional "label" D.string ""
        |> optional "value" D.string ""


decodeChange : D.Decoder Change
decodeChange =
    D.succeed Change
        |> required "path" D.string
        |> optional "kind" decodeKind Updated


{-| An unknown kind reads as a change rather than as a decode failure: a newer
runner naming one should cost a neutral mark, not an empty list.
-}
decodeKind : D.Decoder Kind
decodeKind =
    D.string
        |> D.map
            (\raw ->
                case raw of
                    "add" ->
                        Added

                    "delete" ->
                        Removed

                    _ ->
                        Updated
            )


decodeProgress : D.Decoder Progress
decodeProgress =
    D.succeed Progress
        |> optional "action" D.string ""
        |> optional "path" D.string ""
        |> optional "done" D.int 0
        |> optional "total" D.int 0


decodeResult : D.Decoder Result
decodeResult =
    D.succeed Result
        -- The wire calls it downloads, for one field that means the same on the way out and back.
        |> optional "downloads" D.int 0
        |> optional "deleted" D.int 0
        |> optional "dirsMade" D.int 0
        |> optional "kept" (D.list D.string) []
        |> optional "problems" (D.list D.string) []
        |> optional "failed" (D.list decodeFailure) []


decodeFailure : D.Decoder Failure
decodeFailure =
    D.succeed Failure
        |> required "path" D.string
        |> optional "action" D.string ""
        |> optional "reason" D.string ""
