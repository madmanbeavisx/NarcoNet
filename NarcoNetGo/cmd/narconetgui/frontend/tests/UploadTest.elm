module UploadTest exposing (suite)

{-| The warnings, and the two shapes the server answers an upload with.

Every warning here is a case where installing worked and looks as though it did
not, so a missing one is an evening lost rather than a wrong pixel.

-}

import Expect
import Json.Decode as D
import Test exposing (Test, describe, test)
import Upload


plan : String -> Result String Upload.Plan
plan json =
    D.decodeString Upload.decodePlan json |> Result.mapError D.errorToString


quiet : Upload.Plan
quiet =
    { id = "abc"
    , bytes = 1024
    , restartRequired = False
    , gameRunning = False
    , roots = [ "BepInEx/plugins" ]
    , unservedRoots = []
    , incompatible = []
    , files = []
    }


at : Upload.State -> String -> Upload.Job
at state path =
    let
        job : Upload.Job
        job =
            Upload.queued path
    in
    { job | state = state }


suite : Test
suite =
    describe "Upload"
        [ describe "warnings"
            [ test "an ordinary client mod needs no caveat" <|
                \_ -> Upload.warnings quiet |> Expect.equal []
            , test "a running game is worth saying" <|
                -- The install worked; the game keeps the old copy until restarted.
                \_ ->
                    Upload.warnings { quiet | gameRunning = True }
                        |> List.length
                        |> Expect.equal 1
            , test "a server mod says to restart the server" <|
                \_ ->
                    Upload.warnings { quiet | restartRequired = True }
                        |> List.head
                        |> Maybe.map (String.contains "SPT server")
                        |> Expect.equal (Just True)
            , test "files nothing syncs are named, not merely counted" <|
                \_ ->
                    Upload.warnings { quiet | unservedRoots = [ "EscapeFromTarkov_Data/Managed" ] }
                        |> List.head
                        |> Maybe.map (String.contains "EscapeFromTarkov_Data/Managed")
                        |> Expect.equal (Just True)
            , test "all three at once are all three" <|
                \_ ->
                    Upload.warnings
                        { quiet | gameRunning = True, restartRequired = True, unservedRoots = [ "x" ] }
                        |> List.length
                        |> Expect.equal 3
            ]
        , describe "decodePlan"
            [ test "a plan arrives whole" <|
                \_ ->
                    plan """
                    { "Id": "abc", "Name": "mod.zip", "Bytes": 2048
                    , "RestartRequired": true, "GameRunning": false
                    , "Roots": ["SPT_Runtime/user/mods"], "UnservedRoots": []
                    , "Files": [ { "Path": "SPT_Runtime/user/mods/M/M.dll"
                                 , "Size": 12, "Replaces": true } ] }
                    """
                        |> Result.map (\p -> ( p.id, p.restartRequired, List.length p.files ))
                        |> Expect.equal (Ok ( "abc", True, 1 ))
            , test "a plan missing a warning field fails rather than reading as safe" <|
                -- Defaulting GameRunning to false would silently drop a warning.
                \_ ->
                    plan """{ "Id": "abc", "Bytes": 1, "RestartRequired": false }"""
                        |> Expect.err
            ]
        , describe "decodeReport"
            [ test "a successful install has no failure" <|
                \_ ->
                    D.decodeString Upload.decodeReport """
                    { "Id": "abc", "RestartRequired": false, "GameRunning": false
                    , "UnservedRoots": [], "RenamedAside": []
                    , "Files": [ { "Path": "a", "Replaced": false } ] }
                    """
                        |> Result.map (\r -> ( r.installed, r.failure ))
                        |> Expect.equal (Ok ( 1, Nothing ))
            , test "one that stopped part way says so and still says what it wrote" <|
                -- An install is not a transaction, and hiding a half-installed mod is worse.
                \_ ->
                    D.decodeString Upload.decodeReport """
                    { "Id": "abc", "RestartRequired": false, "GameRunning": false
                    , "UnservedRoots": [], "RenamedAside": []
                    , "Files": [ { "Path": "a", "Replaced": false } ]
                    , "Failure": "could not write 'b'" }
                    """
                        |> Result.map (\r -> ( r.installed, r.failure ))
                        |> Expect.equal (Ok ( 1, Just "could not write 'b'" ))
            ]
        , describe "queued"
            [ test "names a job after the file, not its path" <|
                \_ ->
                    Upload.queued "/home/someone/mods/SAIN-3.2.1.zip"
                        |> .name
                        |> Expect.equal "SAIN-3.2.1.zip"
            , test "a windows path is a path too" <|
                \_ ->
                    Upload.queued "C:\\Users\\someone\\SAIN.zip"
                        |> .name
                        |> Expect.equal "SAIN.zip"
            , test "a fresh job is in line, not started" <|
                \_ -> Upload.queued "/a.zip" |> .state |> Expect.equal Upload.Waiting
            ]
        , describe "next"
            [ test "is the first one still in line" <|
                \_ ->
                    Upload.next [ Upload.queued "/a.zip", Upload.queued "/b.zip" ]
                        |> Expect.equal (Just "/a.zip")
            , test "is nothing while one is on its way" <|
                \_ ->
                    Upload.next [ at Upload.Sending "/a.zip", Upload.queued "/b.zip" ]
                        |> Expect.equal Nothing
            , test "skips the ones already dealt with" <|
                \_ ->
                    Upload.next [ at (Upload.Refused "no") "/a.zip", Upload.queued "/b.zip" ]
                        |> Expect.equal (Just "/b.zip")
            , test "moves past one waiting to be answered" <|
                -- Staged is not in flight: it holds a directory on the server and an answer from the
                -- admin, neither of which stops the next archive being read and sent.
                \_ ->
                    Upload.next [ at (Upload.Staged quiet) "/a.zip", Upload.queued "/b.zip" ]
                        |> Expect.equal (Just "/b.zip")
            , test "is nothing when the queue is empty" <|
                \_ -> Upload.next [] |> Expect.equal Nothing
            ]
        , describe "what would not load here"
            [ test "a mod this SPT would refuse is warned about" <|
                \_ ->
                    Upload.warnings
                        { quiet
                            | incompatible =
                                [ { path = "SPT_Runtime/user/mods/M/m.dll"
                                  , reason = "targets SPT ~4.2.0, and this server is 4.1.3. SPT will not load it."
                                  }
                                ]
                        }
                        |> List.filter (String.contains "will not load it")
                        |> List.length
                        |> Expect.equal 1
            , test "an archive with nothing wrong warns about nothing" <|
                \_ -> Upload.warnings quiet |> Expect.equal []
            ]
            , describe "progress"
        [ test "arrives tagged with the archive it belongs to" <|
            -- Several are queued and they finish in whatever order, so an update has to say which.
            \_ ->
                D.decodeString Upload.decodeProgress
                    """{ "path": "/a.zip", "phase": "sending", "done": 512, "total": 1024 }"""
                    |> Result.mapError D.errorToString
                    |> Expect.equal
                        (Ok { path = "/a.zip", phase = "sending", done = 512, total = 1024 })
        , test "a phase this build has not heard of still carries its numbers" <|
            \_ ->
                D.decodeString Upload.decodeProgress
                    """{ "path": "/a.zip", "phase": "somethingNew", "done": 1, "total": 2 }"""
                    |> Result.map (\held -> ( held.done, held.total ))
                    |> Result.mapError D.errorToString
                    |> Expect.equal (Ok ( 1, 2 ))
        ]
    ]
