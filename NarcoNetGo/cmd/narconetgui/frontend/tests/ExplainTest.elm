module ExplainTest exposing (suite)

{-| The hover text.

Worth pinning because it is the one place the client/server distinction is
spelled out, and a wrong or empty line there leaves the reader with two numbers
and no way to tell them apart.

-}

import Api exposing (Attribution(..), Kind(..), Mod, Version)
import Expect
import Test exposing (Test, describe, test)
import View.Explain as Explain


mod : Maybe Version -> Maybe Version -> Mod
mod client server =
    { id = "x"
    , name = "Fika"
    , clientVersion = client
    , serverVersion = server
    , kind = Mixed
    , attribution = Inferred
    , size = 0
    , files = []
    }


suite : Test
suite =
    describe "View.Explain"
        [ describe "versions"
            [ test "names each half and the file it came from" <|
                \_ ->
                    mod
                        (Just (Version "1.1.7" (Just "BepInEx/plugins/Fika/Fika.Core.dll")))
                        (Just (Version "1.1.6" (Just "SPT_Runtime/user/mods/Fika/Fika.dll")))
                        |> Explain.versions
                        |> Expect.equal
                            ("Your server has:\n"
                                ++ "client plugin 1.1.7 — BepInEx/plugins/Fika/Fika.Core.dll\n"
                                ++ "server mod 1.1.6 — SPT_Runtime/user/mods/Fika/Fika.dll"
                            )
            , test "says what the server holds, never what this machine runs" <|
                -- A listed file may never have been synced here, so the game may not have it at all.
                \_ ->
                    mod (Just (Version "1.1.7" (Just "BepInEx/plugins/Fika/Fika.Core.dll"))) Nothing
                        |> Explain.versions
                        |> Expect.equal "Your server has:\nclient plugin 1.1.7 — BepInEx/plugins/Fika/Fika.Core.dll"
            , test "a version with nowhere to point at still says the number" <|
                \_ ->
                    mod (Just (Version "1.1.7" Nothing)) Nothing
                        |> Explain.versions
                        |> Expect.equal "Your server has:\nclient plugin 1.1.7"
            , test "a mod stating no version says so rather than hovering blank" <|
                \_ ->
                    mod Nothing Nothing
                        |> Explain.versions
                        |> Expect.equal "Nothing here states a version."
            ]
        , describe "kind"
            [ test "says which half a mod is" <|
                \_ ->
                    [ Explain.kind Client, Explain.kind Server ]
                        |> Expect.equal
                            [ "A client plugin, for the game to load once synced."
                            , "A server mod, loaded by SPT itself."
                            ]
            , test "every kind has something to say" <|
                \_ ->
                    [ Client, Server, Mixed, Unattributed ]
                        |> List.map (Explain.kind >> String.isEmpty)
                        |> Expect.equal [ False, False, False, False ]
            ]
        , describe "one half at a time"
            [ test "says the server holds it, for the page that labels the sides itself" <|
                \_ ->
                    Explain.serverSide (Version "1.1.6" (Just "SPT_Runtime/user/mods/Fika/Fika.dll"))
                        |> Expect.equal "Your server has a server mod 1.1.6 — SPT_Runtime/user/mods/Fika/Fika.dll"
            ]
        ]
