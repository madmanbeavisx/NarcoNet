module ServersTest exposing (suite)

{-| Which server the window looks at.

The distinction that matters is `pinned`: a shortcut said which server this is,
and offering a choice on top of that would make the shortcut a lie.

-}

import Api
import Expect
import Json.Decode as D
import Test exposing (Test, describe, test)


decode : String -> Result String Api.Choice
decode json =
    D.decodeString Api.decodeChoice json |> Result.mapError D.errorToString


suite : Test
suite =
    describe "Api.decodeChoice"
        [ test "an ambiguous launcher arrives with nothing settled and a reason" <|
            \_ ->
                decode """
                { "installFound": true, "chosen": "", "pinned": false
                , "reason": "your launcher knows more than one server"
                , "servers": [ { "id": "a", "name": "Friends", "label": "Friends (10.0.0.5:6969)", "url": "https://10.0.0.5:6969" } ] }
                """
                    |> Result.map (\choice -> ( choice.chosen, choice.reason /= "", List.length choice.servers ))
                    |> Expect.equal (Ok ( "", True, 1 ))
        , test "a shortcut's server arrives pinned" <|
            \_ ->
                decode """
                { "installFound": true, "chosen": "a", "pinned": true, "servers": [] }
                """
                    |> Result.map (\choice -> ( choice.chosen, choice.pinned ))
                    |> Expect.equal (Ok ( "a", True ))
        , test "no install is not the same as no server" <|
            -- The window still looks at the local server from outside an install; what it cannot do
            -- is sync, and that is what installFound gates.
            \_ ->
                decode """
                { "installFound": false, "chosen": "1721162719", "servers": [] }
                """
                    |> Result.map (\choice -> ( choice.installFound, choice.chosen ))
                    |> Expect.equal (Ok ( False, "1721162719" ))
        , test "a server this build has no field for is still listed" <|
            \_ ->
                decode """
                { "installFound": true, "servers": [ { "id": "a", "label": "Solo", "somethingNew": 1 } ] }
                """
                    |> Result.map (List.length << .servers)
                    |> Expect.equal (Ok 1)
        ]
