module UpdateTest exposing (suite)

{-| State changes worth pinning on their own.
-}

import Drawer
import Expect
import Model
import Msg exposing (Msg(..))
import Sync
import Test exposing (Test, describe, test)
import Update


run : List Sync.Fact -> List Sync.Fact
run facts =
    List.foldl
        (\fact model -> Tuple.first (Update.update (SyncEvent (Sync.Stated fact)) model))
        Model.init
        facts
        |> .syncFacts


finish : Sync.State -> Sync.State
finish state =
    Update.update (SyncFinished (Ok ())) { init | sync = state }
        |> Tuple.first
        |> .sync


init : Model.Model
init =
    Model.init


toggle : Drawer.Drawer -> Model.Model -> Drawer.Drawer
toggle wanted model =
    Update.update (ToggleDrawer wanted) model |> Tuple.first |> .drawer


suite : Test
suite =
    describe "Update"
        [ describe "what a finished run claims"
            [ test "a run that found nothing to do is the one thing entitled to say in step" <|
                -- It got there by comparing every file, which is the only check that can say it.
                \_ -> finish Sync.Running |> Expect.equal Sync.InStep
            , test "a run that applied changes keeps its result rather than claiming a state" <|
                -- Finishing a sync is not being in step: a file that would not download is still
                -- wrong afterwards, and nothing has compared since.
                \_ ->
                    let
                        result : Sync.Result
                        result =
                            { downloaded = 1
                            , deleted = 0
                            , dirsMade = 0
                            , kept = []
                            , problems = [ "downloading a/b.dll: hash mismatch" ]
                            , failed = [ { path = "a/b.dll", action = "download", reason = "hash mismatch" } ]
                            }
                    in
                    finish (Sync.Done result) |> Expect.equal (Sync.Done result)
            ]
        , describe "the side panel"
            [ test "the rail button opens it" <|
                \_ ->
                    toggle Drawer.System init |> Expect.equal Drawer.System
            , test "the same button closes what it opened" <|
                -- A second press is always the way back, so nothing can be opened and then stuck.
                \_ ->
                    init
                        |> toggle Drawer.System
                        |> (\open -> toggle Drawer.System { init | drawer = open })
                        |> Expect.equal Drawer.Closed
            ]
        , describe "standing facts"
            [ test "are kept in the order the run states them" <|
                \_ ->
                    run [ { label = "install", value = "C:\\spt410" }, { label = "server", value = "Figaro" } ]
                        |> List.map .label
                        |> Expect.equal [ "install", "server" ]
            , test "a restated fact replaces rather than repeats" <|
                -- A second run states them all again. Appending would leave two answers to the same
                -- question on screen, the stale one first.
                \_ ->
                    run
                        [ { label = "server", value = "Figaro" }
                        , { label = "server", value = "Somewhere else" }
                        ]
                        |> Expect.equal [ { label = "server", value = "Somewhere else" } ]
            ]
        ]
