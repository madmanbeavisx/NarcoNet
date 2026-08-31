module UpdateTest exposing (suite)

{-| State changes worth pinning on their own.
-}

import Api
import Drawer
import Expect
import Json.Encode as E
import Model
import Screen
import Msg exposing (Msg(..))
import Sync
import Test exposing (Test, describe, test)
import Update
import Upload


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


steps : List Msg -> Model.Model -> Model.Model
steps msgs model =
    List.foldl step model msgs


{-| Each archive and where it has got to, in queue order.
-}
states : Model.Model -> List ( String, String )
states model =
    List.map (\job -> ( job.name, where_ job.state )) model.jobs


where_ : Upload.State -> String
where_ state =
    case state of
        Upload.Waiting ->
            "waiting"

        Upload.Inspecting ->
            "inspecting"

        Upload.Checked ->
            "checked"

        Upload.Sending ->
            "sending"

        Upload.Staged _ ->
            "staged"

        Upload.Installing ->
            "installing"

        Upload.Installed _ ->
            "installed"

        Upload.Refused _ ->
            "refused"


{-| A local check that read the archive through and found nothing to object to.
-}
clean : E.Value
clean =
    E.object [ ( "checked", E.bool True ), ( "read", E.bool True ) ]


{-| A local check that found the archive laid out for somewhere else.
-}
misplaced : E.Value
misplaced =
    E.object
        [ ( "checked", E.bool True )
        , ( "refused"
          , E.list identity
                [ E.object
                    [ ( "Path", E.string "wrong/place.dll" )
                    , ( "Reason", E.string "is not under any upload root" )
                    ]
                ]
          )
        ]


plan : String -> E.Value
plan id =
    E.object
        [ ( "Id", E.string id )
        , ( "Bytes", E.int 10 )
        , ( "RestartRequired", E.bool False )
        , ( "GameRunning", E.bool False )
        , ( "Roots", E.list E.string [] )
        , ( "UnservedRoots", E.list E.string [] )
        , ( "Files", E.list E.string [] )
        ]


report : E.Value
report =
    E.object
        [ ( "RestartRequired", E.bool False )
        , ( "GameRunning", E.bool False )
        , ( "UnservedRoots", E.list E.string [] )
        , ( "RenamedAside", E.list E.string [] )
        , ( "Files", E.list E.string [] )
        ]


{-| One archive from dropped to staged, which is where it waits to be answered.
-}
upTo : String -> List Msg
upTo path =
    [ Preflighted path (Ok clean), UploadStaged path (Ok (plan path)) ]


{-| Every archive in a drop read through, which is what happens before any is sent.
-}
read : List String -> List Msg
read paths =
    List.map (\path -> Preflighted path (Ok clean)) paths


{-| Each one arriving at the server, in the order the queue sends them.
-}
arriving : List String -> List Msg
arriving paths =
    List.map (\path -> UploadStaged path (Ok (plan path))) paths


waypoints : Api.Plugin
waypoints =
    { guid = "com.waypoints", version = "1.6.0", path = "BepInEx/plugins/Waypoints/Waypoints.dll" }


{-| A local check that read the archive through and found it holds and asks for these.
-}
declaring : List String -> List String -> E.Value
declaring provides requires =
    E.object
        [ ( "checked", E.bool True )
        , ( "read", E.bool True )
        , ( "provides"
          , E.list identity
                (List.map
                    (\guid ->
                        E.object
                            [ ( "guid", E.string guid )
                            , ( "version", E.string "1.6.0" )
                            , ( "path", E.string "BepInEx/plugins/M/M.dll" )
                            ]
                    )
                    provides
                )
          )
        , ( "requires"
          , E.list identity
                (List.map
                    (\guid ->
                        E.object
                            [ ( "guid", E.string guid )
                            , ( "hard", E.bool True )
                            , ( "path", E.string "BepInEx/plugins/M/M.dll" )
                            ]
                    )
                    requires
                )
          )
        ]


{-| A drop where every archive has been read, against a server serving `installed`.
-}
queued : List Api.Plugin -> List ( String, List String, List String ) -> Model.Model
queued installed archives =
    init
        |> step (ModsLoaded (Ok { mods = [], plugins = installed }))
        |> step (FilesPicked (List.map (\( path, _, _ ) -> path) archives))
        |> steps
            (List.map
                (\( path, provides, requires ) ->
                    Preflighted path (Ok (declaring provides requires))
                )
                archives
            )


{-| What the first archive in the queue is short of.
-}
reported : Model.Model -> List String
reported model =
    List.head model.jobs
        |> Maybe.map (Upload.unmet model.plugins model.jobs)
        |> Maybe.withDefault []
        |> List.map .guid


unmetAfter : List Api.Plugin -> List ( String, List String, List String ) -> List String
unmetAfter installed archives =
    reported (queued installed archives)


{-| An archive in line with nothing on its way to make it wait.

Read off the states rather than asked of `Upload.next`, so this says the update
loop started the next one and not merely that it could have worked out which.

-}
stalled : Model.Model -> Bool
stalled model =
    let
        reached : List String
        reached =
            List.map (\job -> where_ job.state) model.jobs
    in
    List.any (\one -> List.member one [ "waiting", "checked" ]) reached
        && not (List.any (\one -> List.member one [ "inspecting", "sending", "installing" ]) reached)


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
        , describe "the upload queue"
            [ test "several dropped at once all queue, and the first starts" <|
                \_ ->
                    step (FilesPicked [ "/a.zip", "/b.zip", "/c.zip" ]) init
                        |> states
                        |> Expect.equal
                            [ ( "a.zip", "inspecting" )
                            , ( "b.zip", "waiting" )
                            , ( "c.zip", "waiting" )
                            ]
            , test "each one reaching the server hands over to the next" <|
                -- A mod and its dependencies go in as one drop, so stopping after the first leaves
                -- the rest sitting there forever.
                \_ ->
                    let
                        dropped : List String
                        dropped =
                            [ "/a.zip", "/b.zip", "/c.zip" ]
                    in
                    init
                        |> step (FilesPicked dropped)
                        |> steps (read dropped ++ arriving dropped)
                        |> states
                        |> Expect.equal
                            [ ( "a.zip", "staged" )
                            , ( "b.zip", "staged" )
                            , ( "c.zip", "staged" )
                            ]
            , test "the whole drop is read before any of it is sent" <|
                -- An archive not yet read may hold what another one is asking for, so nothing
                -- reaches a decision until every card has said what it holds.
                \_ ->
                    let
                        reading : Model.Model
                        reading =
                            init
                                |> step (FilesPicked [ "/a.zip", "/b.zip", "/c.zip" ])
                                |> step (Preflighted "/a.zip" (Ok clean))
                    in
                    ( states reading
                    , states (steps [ Preflighted "/b.zip" (Ok clean), Preflighted "/c.zip" (Ok clean) ] reading)
                    )
                        |> Expect.equal
                            ( [ ( "a.zip", "checked" ), ( "b.zip", "inspecting" ), ( "c.zip", "waiting" ) ]
                            , [ ( "a.zip", "sending" ), ( "b.zip", "checked" ), ( "c.zip", "checked" ) ]
                            )
            , test "only one is on its way at a time" <|
                -- The server refuses a second upload while one is in flight.
                \_ ->
                    init
                        |> step (FilesPicked [ "/a.zip", "/b.zip" ])
                        |> steps [ Preflighted "/a.zip" (Ok clean), Preflighted "/b.zip" (Ok clean) ]
                        |> states
                        |> Expect.equal [ ( "a.zip", "sending" ), ( "b.zip", "checked" ) ]
            , test "a refused archive does not take the queue down with it" <|
                \_ ->
                    init
                        |> step (FilesPicked [ "/a.zip", "/b.zip" ])
                        |> step (Preflighted "/a.zip" (Ok misplaced))
                        |> states
                        |> Expect.equal [ ( "a.zip", "refused" ), ( "b.zip", "inspecting" ) ]
            , test "one the server turned away does not either" <|
                \_ ->
                    init
                        |> step (FilesPicked [ "/a.zip", "/b.zip" ])
                        |> step (Preflighted "/a.zip" (Ok clean))
                        |> step (UploadStaged "/a.zip" (Err "413 too large"))
                        |> states
                        |> Expect.equal [ ( "a.zip", "refused" ), ( "b.zip", "inspecting" ) ]
            , test "installing one holds the queue until it is done" <|
                \_ ->
                    let
                        installing : Model.Model
                        installing =
                            init
                                |> step (FilesPicked [ "/a.zip" ])
                                |> steps (upTo "/a.zip")
                                |> step (Install "/a.zip" "/a.zip")
                                |> step (FilesPicked [ "/b.zip" ])
                    in
                    ( states installing
                    , states (step (UploadInstalled "/a.zip" (Ok report)) installing)
                    )
                        |> Expect.equal
                            ( [ ( "a.zip", "installing" ), ( "b.zip", "waiting" ) ]
                            , [ ( "a.zip", "installed" ), ( "b.zip", "inspecting" ) ]
                            )
            , test "discarding one that is holding the queue lets the next go" <|
                \_ ->
                    init
                        |> step (FilesPicked [ "/a.zip" ])
                        |> steps (upTo "/a.zip")
                        |> step (Install "/a.zip" "/a.zip")
                        |> step (FilesPicked [ "/b.zip" ])
                        |> step (Discarded "/a.zip")
                        |> states
                        |> Expect.equal [ ( "b.zip", "inspecting" ) ]
            , test "nothing is ever left in line while the queue sits idle" <|
                -- The whole failure: a queue that stops after the first archive and never picks up
                -- again, leaving the rest showing a step they are not on.
                \_ ->
                    let
                        drive : List Msg
                        drive =
                            [ FilesPicked [ "/a.zip", "/b.zip", "/c.zip" ]
                            , Preflighted "/a.zip" (Ok clean)
                            , Preflighted "/b.zip" (Ok clean)
                            , Preflighted "/c.zip" (Ok misplaced)
                            , UploadStaged "/a.zip" (Ok (plan "/a.zip"))
                            , Install "/a.zip" "/a.zip"
                            , UploadInstalled "/a.zip" (Ok report)
                            , UploadStaged "/b.zip" (Ok (plan "/b.zip"))
                            ]

                        ( ended, stalls ) =
                            List.foldl
                                (\msg ( model, seen ) ->
                                    let
                                        moved : Model.Model
                                        moved =
                                            step msg model
                                    in
                                    ( moved, seen ++ [ stalled moved ] )
                                )
                                ( init, [] )
                                drive
                    in
                    ( List.member True stalls, states ended )
                        |> Expect.equal
                            ( False
                            , [ ( "a.zip", "installed" )
                              , ( "b.zip", "staged" )
                              , ( "c.zip", "refused" )
                              ]
                            )
            , test "an archive already in the queue is not queued twice" <|
                \_ ->
                    init
                        |> step (FilesPicked [ "/a.zip", "/b.zip" ])
                        |> step (FilesPicked [ "/b.zip", "/c.zip" ])
                        |> states
                        |> List.map Tuple.first
                        |> Expect.equal [ "a.zip", "b.zip", "c.zip" ]
            , test "a drop while one is on its way starts nothing new" <|
                \_ ->
                    init
                        |> step (FilesPicked [ "/a.zip" ])
                        |> step (FilesPicked [ "/b.zip" ])
                        |> states
                        |> Expect.equal [ ( "a.zip", "inspecting" ), ( "b.zip", "waiting" ) ]
            ]
        , describe "what a drop depends on"
            [ test "the server's plugins arrive with its mod list" <|
                \_ ->
                    step (ModsLoaded (Ok { mods = [], plugins = [ waypoints ] })) init
                        |> .plugins
                        |> List.map .guid
                        |> Expect.equal [ "com.waypoints" ]
            , test "an archive keeps what reading it found" <|
                \_ ->
                    init
                        |> step (FilesPicked [ "/sain.zip" ])
                        |> step (Preflighted "/sain.zip" (Ok (declaring [] [ "com.waypoints" ])))
                        |> .jobs
                        |> List.concatMap (List.map .guid << .requires)
                        |> Expect.equal [ "com.waypoints" ]
            , test "a dependency the server already serves is not complained about" <|
                -- SAIN on its own, because Waypoints has been installed for months.
                \_ ->
                    unmetAfter [ waypoints ] [ ( "/sain.zip", [], [ "com.waypoints" ] ) ]
                        |> Expect.equal []
            , test "a dependency the same drop provides is not complained about" <|
                -- The mod and its dependency dropped together, which is what started all this.
                \_ ->
                    unmetAfter []
                        [ ( "/sain.zip", [], [ "com.waypoints" ] )
                        , ( "/waypoints.zip", [ "com.waypoints" ], [] )
                        ]
                        |> Expect.equal []
            , test "a dependency nothing anywhere provides is complained about" <|
                \_ ->
                    unmetAfter [] [ ( "/sain.zip", [], [ "com.waypoints" ] ) ]
                        |> Expect.equal [ "com.waypoints" ]
            , test "clearing the archive that was providing it brings the complaint back" <|
                -- Worked out when the card is drawn, so what one card says follows what the others
                -- are still going to do.
                \_ ->
                    let
                        both : Model.Model
                        both =
                            queued []
                                [ ( "/sain.zip", [], [ "com.waypoints" ] )
                                , ( "/waypoints.zip", [ "com.waypoints" ], [] )
                                ]
                    in
                    ( reported both, reported (step (Forget "/waypoints.zip") both) )
                        |> Expect.equal ( [], [ "com.waypoints" ] )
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
