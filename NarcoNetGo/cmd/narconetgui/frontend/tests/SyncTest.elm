module SyncTest exposing (suite)

{-| The sync confirm.

The rule worth pinning hardest is that SKIP UPDATE is not a cancel: it applies
what the server pins and declines the rest. Offering it where nothing is
optional would put a button on screen that does what CONTINUE does under a name
saying the opposite.

-}

import Expect
import Json.Decode as D
import Sync
import Test exposing (Test, describe, test)


plan : List String -> List String -> Bool -> Sync.Plan
plan optional required hasRemovals =
    { downloads = List.length optional + List.length required
    , deletions = 0
    , optional = optional
    , required = required
    , hasRemovals = hasRemovals
    }


decode : String -> Result String Sync.Event
decode json =
    D.decodeString Sync.decodeEvent json |> Result.mapError D.errorToString


suite : Test
suite =
    describe "Sync"
        [ describe "whether SKIP UPDATE is offered"
            [ test "offered when something is optional" <|
                \_ ->
                    Sync.canSkip (plan [ "Optional.dll" ] [ "Pinned.json" ] False)
                        |> Expect.equal True
            , test "withheld when the server pins everything" <|
                -- There would be nothing left to decline, so the button would lie about what it did.
                \_ ->
                    Sync.canSkip (plan [] [ "Pinned.json" ] False)
                        |> Expect.equal False
            ]
        , describe "whether Keep deleted files is offered"
            [ test "offered when something would be deleted" <|
                \_ -> Sync.keepDeletedOffered (plan [ "a" ] [] True) |> Expect.equal True
            , test "withheld when nothing would be" <|
                \_ -> Sync.keepDeletedOffered (plan [ "a" ] [] False) |> Expect.equal False
            ]
        , describe "the summary"
            [ test "names only what there is" <|
                \_ ->
                    Sync.summary { downloads = 12, deletions = 0, optional = [], required = [], hasRemovals = False }
                        |> Expect.equal "12 to download"
            , test "names both when there are both" <|
                \_ ->
                    Sync.summary { downloads = 12, deletions = 3, optional = [], required = [], hasRemovals = True }
                        |> Expect.equal "12 to download · 3 to delete"
            ]
        , describe "decoding what a run says"
            [ test "a plan arrives split" <|
                \_ ->
                    decode """
                    { "kind": "plan", "downloads": 2, "deletions": 1
                    , "optional": ["Optional.dll"], "required": ["Pinned.json"], "hasRemovals": true }
                    """
                        |> Expect.equal
                            (Ok
                                (Sync.Planned
                                    { downloads = 2
                                    , deletions = 1
                                    , optional = [ "Optional.dll" ]
                                    , required = [ "Pinned.json" ]
                                    , hasRemovals = True
                                    }
                                )
                            )
            , test "the question is its own event, since the plan comes first" <|
                \_ -> decode """{ "kind": "confirm" }""" |> Expect.equal (Ok Sync.Asking)
            , test "progress carries where it has got to" <|
                \_ ->
                    decode """{ "kind": "progress", "action": "downloading", "path": "a.dll", "done": 3, "total": 9 }"""
                        |> Expect.equal
                            (Ok (Sync.Progressed { action = "downloading", path = "a.dll", done = 3, total = 9 }))
            , test "a result counts what happened" <|
                \_ ->
                    decode """{ "kind": "result", "downloads": 4, "deleted": 1 }"""
                        |> Expect.equal
                            (Ok (Sync.Finished { downloaded = 4, deleted = 1, dirsMade = 0, kept = [], problems = [] }))
            , test "anything else is a line of commentary rather than a failure" <|
                -- A newer runner saying something this build has not heard of should read as a log
                -- line, not stop the sync screen dead.
                \_ ->
                    decode """{ "kind": "note", "level": "warn", "text": "something" }"""
                        |> Expect.equal
                            (Ok (Sync.Said { level = "warn", text = "something", paths = [] }))
            , test "a field this build does not know about is not a failure" <|
                \_ ->
                    decode """{ "kind": "progress", "done": 1, "total": 2, "somethingNew": true }"""
                        |> Result.map (always ())
                        |> Expect.equal (Ok ())
            ]
        ]
