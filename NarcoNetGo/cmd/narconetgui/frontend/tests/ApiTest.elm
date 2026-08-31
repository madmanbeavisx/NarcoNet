module ApiTest exposing (suite)

{-| Decoding the mod list.

The JSON here is written the way the server writes it, so a change to the
contract that this does not follow shows up as a failure rather than as an
empty screen.

-}

import Api exposing (Attribution(..), Kind(..))
import Expect
import Json.Decode as D
import Test exposing (Test, describe, test)


decode : String -> Result String (List Api.Mod)
decode json =
    inventory json |> Result.map .mods


inventory : String -> Result String Api.Inventory
inventory json =
    D.decodeString Api.decodeInventory json |> Result.mapError D.errorToString


one : String -> Result String Api.Mod
one json =
    decode json |> Result.andThen (List.head >> Result.fromMaybe "no mods decoded")


mixed : String
mixed =
    """
    { "Mods": [ { "Id": "BepInEx/plugins/Fika"
                , "Name": "Fika"
                , "ClientVersion": "1.1.7"
                , "ClientVersionPath": "BepInEx/plugins/Fika/Fika.Core.dll"
                , "ServerVersion": "1.1.6"
                , "ServerVersionPath": "SPT_Runtime/user/mods/Fika/Fika.dll"
                , "Kind": "mixed"
                , "Attribution": "inferred"
                , "Size": 1024
                , "Files": [ { "Path": "BepInEx/plugins/Fika/Fika.Core.dll", "Size": 1024 } ] } ] }
    """


suite : Test
suite =
    describe "Api"
        [ test "a mod arrives whole" <|
            \_ ->
                one mixed
                    |> Result.map (\mod -> ( mod.name, mod.kind, List.length mod.files ))
                    |> Expect.equal (Ok ( "Fika", Mixed, 1 ))
        , test "both versions survive, because they can disagree" <|
            \_ ->
                one mixed
                    |> Result.map (\mod -> ( Maybe.map .number mod.clientVersion, Maybe.map .number mod.serverVersion ))
                    |> Expect.equal (Ok ( Just "1.1.7", Just "1.1.6" ))
        , test "a version arrives with the file it was read from" <|
            -- Without it the hover text can only repeat the number back.
            \_ ->
                one mixed
                    |> Result.map (\mod -> Maybe.andThen .path mod.serverVersion)
                    |> Expect.equal (Ok (Just "SPT_Runtime/user/mods/Fika/Fika.dll"))
        , test "a server too old to say where still reports the version" <|
            \_ ->
                one """
                { "Mods": [ { "Id": "x", "Name": "Old", "ClientVersion": "1.0.0", "ServerVersion": null
                            , "Kind": "client", "Attribution": "recorded", "Size": 0, "Files": [] } ] }
                """
                    |> Result.map (\mod -> Maybe.map (\version -> ( version.number, version.path )) mod.clientVersion)
                    |> Expect.equal (Ok (Just ( "1.0.0", Nothing )))
        , test "a missing version is absent rather than a failure" <|
            \_ ->
                one """
                { "Mods": [ { "Id": "x", "Name": "Quiet", "ClientVersion": null, "ServerVersion": null
                            , "Kind": "client", "Attribution": "recorded", "Size": 0, "Files": [] } ] }
                """
                    |> Result.map .clientVersion
                    |> Expect.equal (Ok Nothing)
        , test "a kind this build has never heard of is not a failure" <|
            -- A newer server naming a kind should cost one odd badge, not an empty screen.
            \_ ->
                one """
                { "Mods": [ { "Id": "x", "Name": "Future", "ClientVersion": null, "ServerVersion": null
                            , "Kind": "something-new", "Attribution": "recorded", "Size": 0, "Files": [] } ] }
                """
                    |> Result.map .kind
                    |> Expect.equal (Ok Unattributed)
        , test "an unknown attribution is treated as worked out, not as known" <|
            -- The safe direction: claiming knowledge NarcoNet does not have is the worse mistake.
            \_ ->
                one """
                { "Mods": [ { "Id": "x", "Name": "Future", "ClientVersion": null, "ServerVersion": null
                            , "Kind": "client", "Attribution": "something-new", "Size": 0, "Files": [] } ] }
                """
                    |> Result.map .attribution
                    |> Expect.equal (Ok Inferred)
        , test "an empty server decodes to no mods" <|
            \_ -> decode """{ "Mods": [] }""" |> Expect.equal (Ok [])
        , test "a missing field fails rather than defaulting" <|
            \_ ->
                one """{ "Mods": [ { "Id": "x", "Name": "Half" } ] }"""
                    |> Expect.err
        , describe "attributionLabel"
            [ test "says nothing about a mod NarcoNet installed" <|
                \_ -> Api.attributionLabel Recorded |> Expect.equal Nothing
            , test "marks one it worked out" <|
                \_ -> Api.attributionLabel Inferred |> Expect.equal (Just "inferred")
            , test "marks one it half worked out" <|
                \_ -> Api.attributionLabel Partial |> Expect.equal (Just "partly inferred")
            ]
            , describe "decodeSystem"
        [ test "the server's own values arrive as it reported them" <|
            -- The upload checks are made against exactly these, so the panel must show what the
            -- server said rather than anything worked out at this end.
            \_ ->
                D.decodeString Api.decodeSystem """
                { "clientVersion": "1.5.2", "installFound": true, "installRoot": "C:\\\\spt410"
                , "server": "https://figaro.home.arpa:6969", "sptVersion": "4.1.3"
                , "pathCasing": "sensitive", "uploadRoots": ["BepInEx/plugins"] }
                """
                    |> Result.map (\system -> ( system.sptVersion, system.pathCasing, system.uploadRoots ))
                    |> Result.mapError D.errorToString
                    |> Expect.equal (Ok ( "4.1.3", "sensitive", [ "BepInEx/plugins" ] ))
        , test "a server too old to answer leaves them empty rather than guessed" <|
            \_ ->
                D.decodeString Api.decodeSystem """{ "clientVersion": "1.5.2" }"""
                    |> Result.map (\system -> ( system.sptVersion, system.pathCasing ))
                    |> Result.mapError D.errorToString
                    |> Expect.equal (Ok ( "", "" ))
        ]
    ]
