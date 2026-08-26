module UpdateTest exposing (suite)

{-| State changes worth pinning on their own.
-}

import Drawer
import Expect
import Model
import Screen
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


step : Msg -> Model.Model -> Model.Model
step msg model =
    Update.update msg model |> Tuple.first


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
        , describe "the menu"
            [ test "opens and closes on the same button" <|
                \_ ->
                    let
                        opened : Model.Model
                        opened =
                            step ToggleMenu init
                    in
                    ( opened.menu, (step ToggleMenu opened).menu )
                        |> Expect.equal ( True, False )
            , test "choosing a screen closes it" <|
                -- It covers the thing that was just chosen.
                \_ ->
                    { init | menu = True }
                        |> step (GoToScreen Screen.Upload)
                        |> (\model -> ( model.menu, model.screen ))
                        |> Expect.equal ( False, Screen.Upload )
            , test "every entry is somewhere to go, not something to toggle" <|
                -- Picking the panel twice is not a way of asking to leave it: at this size the menu
                -- is a list of destinations, and arriving twice still means arriving.
                \_ ->
                    { init | menu = True }
                        |> step (GoToPanel Drawer.System)
                        |> (\model -> step (GoToPanel Drawer.System) { model | menu = True })
                        |> .drawer
                        |> Expect.equal Drawer.System
            , test "choosing a screen leaves the panel behind" <|
                -- The panel covers the page here, so leaving it open would mean picking a screen and
                -- still looking at the panel, with no way out but the menu again.
                \_ ->
                    { init | menu = True, drawer = Drawer.System }
                        |> step (GoToScreen Screen.Mods)
                        |> (\model -> ( model.drawer, model.screen ))
                        |> Expect.equal ( Drawer.Closed, Screen.Mods )
            ]
        , describe "the side panel"
            [ test "the rail button still toggles, where the panel sits beside the page" <|
                -- Unlike the menu: there the panel is a sidecar, and pressing the lit button to put
                -- it away is how every such rail works.
                \_ ->
                    init
                        |> toggle Drawer.System
                        |> (\open -> toggle Drawer.System { init | drawer = open })
                        |> Expect.equal Drawer.Closed
            , test "the rail button opens it" <|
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
