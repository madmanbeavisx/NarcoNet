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
    , optional = List.map added optional
    , required = List.map added required
    , hasRemovals = hasRemovals
    }


added : String -> Sync.Change
added path =
    { path = path, kind = Sync.Added }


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
        , describe "standing facts"
            [ test "arrive as a label and a value, not as a line of prose" <|
                -- The window puts them in a panel of their own, so it must not have to pick them
                -- back out of a sentence it was handed.
                \_ ->
                    decode """{ "kind": "fact", "label": "install", "value": "C:\\\\spt410" }"""
                        |> Expect.equal (Ok (Sync.Stated { label = "install", value = "C:\\spt410" }))
            , test "a fact is not a log line" <|
                \_ ->
                    decode """{ "kind": "fact", "label": "server", "value": "Figaro" }"""
                        |> Result.map
                            (\event ->
                                case event of
                                    Sync.Said _ ->
                                        "log"

                                    Sync.Stated _ ->
                                        "fact"

                                    _ ->
                                        "other"
                            )
                        |> Expect.equal (Ok "fact")
            ]
        , describe "what each change is marked with"
            [ test "borrowed from every diff anyone has already read" <|
                \_ ->
                    List.map Sync.mark [ Sync.Added, Sync.Updated, Sync.Removed ]
                        |> Expect.equal [ "+", "M", "-" ]
            , test "a kind this build has never heard of is a change, not a decode failure" <|
                -- A newer runner naming one should cost a neutral mark, not an empty list.
                \_ ->
                    decode """
                    { "kind": "plan", "optional": [ { "path": "x", "kind": "somethingNew" } ] }
                    """
                        |> Result.map
                            (\event ->
                                case event of
                                    Sync.Planned decoded ->
                                        List.map .kind decoded.optional

                                    _ ->
                                        []
                            )
                        |> Expect.equal (Ok [ Sync.Updated ])
            , test "a change with no kind at all still lists its path" <|
                \_ ->
                    decode """{ "kind": "plan", "optional": [ { "path": "x" } ] }"""
                        |> Result.map
                            (\event ->
                                case event of
                                    Sync.Planned decoded ->
                                        List.map .path decoded.optional

                                    _ ->
                                        []
                            )
                        |> Expect.equal (Ok [ "x" ])
            ]
        , describe "decoding what a run says"
            [ test "a plan arrives split" <|
                \_ ->
                    decode """
                    { "kind": "plan", "downloads": 2, "deletions": 1
                    , "optional": [ { "path": "Optional.dll", "kind": "add" } ]
                    , "required": [ { "path": "Pinned.json", "kind": "delete" } ]
                    , "hasRemovals": true }
                    """
                        |> Expect.equal
                            (Ok
                                (Sync.Planned
                                    { downloads = 2
                                    , deletions = 1
                                    , optional = [ { path = "Optional.dll", kind = Sync.Added } ]
                                    , required = [ { path = "Pinned.json", kind = Sync.Removed } ]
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
                            (Ok
                                (Sync.Finished
                                    { downloaded = 4
                                    , deleted = 1
                                    , dirsMade = 0
                                    , kept = []
                                    , problems = []
                                    , failed = []
                                    }
                                )
                            )
            , test "a result names the files it could not apply" <|
                -- "0 downloaded" and a paragraph of prose is not enough to act on.
                \_ ->
                    decode """
                    { "kind": "result", "downloads": 0
                    , "failed": [ { "path": "a/b.dll", "action": "download", "reason": "hash mismatch" } ] }
                    """
                        |> Result.map
                            (\event ->
                                case event of
                                    Sync.Finished result ->
                                        List.map (\f -> ( f.path, f.action )) result.failed

                                    _ ->
                                        []
                            )
                        |> Expect.equal (Ok [ ( "a/b.dll", "download" ) ])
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
