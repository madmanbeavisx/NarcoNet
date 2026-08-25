module DriftTest exposing (suite)

{-| This machine's copy against the server's.

The case worth pinning hardest is the one where there is no install: saying
"you do not have this" about a machine that was never a game install would be
inventing an answer, and it would say it about every mod at once.

-}

import Api exposing (Attribution(..), Kind(..), Local, Mod, Version)
import Dict
import Expect
import Test exposing (Test, describe, test)
import View.Drift as Drift


clientPath : String
clientPath =
    "BepInEx/plugins/Fika/Fika.Core.dll"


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


onServer : Mod
onServer =
    mod (Just (Version "1.1.7" (Just clientPath))) Nothing


install : List ( String, String ) -> Local
install versions =
    { found = True, versions = Dict.fromList versions }


suite : Test
suite =
    describe "View.Drift"
        [ test "an install holding the same version says nothing to do" <|
            \_ ->
                Drift.of_ (install [ ( clientPath, "1.1.7" ) ]) onServer
                    |> Expect.equal Drift.Same
        , test "an older copy here is reported with both numbers" <|
            \_ ->
                Drift.of_ (install [ ( clientPath, "1.1.6" ) ]) onServer
                    |> Expect.equal (Drift.Differs { local = "1.1.6", server = "1.1.7" })
        , test "an install without the file has not got it" <|
            \_ ->
                Drift.of_ (install []) onServer
                    |> Expect.equal Drift.Absent
        , test "no install here claims nothing about the files" <|
            -- The window runs from anywhere. Absent and unknown are not the same answer, and
            -- treating them alike would mark every mod as missing at once.
            \_ ->
                Drift.of_ { found = False, versions = Dict.empty } onServer
                    |> Expect.equal Drift.NoInstall
        , test "a version the server gave no file for was never looked for" <|
            -- An older server sends the number without the path. Calling that missing would accuse
            -- the reader of not having a file nothing ever went looking for.
            \_ ->
                mod (Just (Version "1.1.7" Nothing)) Nothing
                    |> Drift.of_ (install [ ( clientPath, "1.1.6" ) ])
                    |> Expect.equal Drift.Unchecked
        , test "a mod the server states no version for cannot drift" <|
            \_ ->
                Drift.of_ (install [ ( clientPath, "1.1.6" ) ]) (mod Nothing Nothing)
                    |> Expect.equal Drift.Unchecked
        , test "a server-only mod is compared on its server half" <|
            \_ ->
                mod Nothing (Just (Version "1.0.4" (Just "SPT_Runtime/user/mods/Fika/Fika.dll")))
                    |> Drift.of_ (install [ ( "SPT_Runtime/user/mods/Fika/Fika.dll", "1.0.3" ) ])
                    |> Expect.equal (Drift.Differs { local = "1.0.3", server = "1.0.4" })
        , describe "what the cell reads"
            [ test "leads with this machine's number when they differ" <|
                \_ ->
                    Drift.shown (Drift.Differs { local = "1.1.6", server = "1.1.7" }) "1.1.7"
                        |> Expect.equal "1.1.6 → 1.1.7"
            , test "says only the server's when there is nothing to add" <|
                \_ ->
                    [ Drift.Same, Drift.NoInstall, Drift.Absent ]
                        |> List.map (\state -> Drift.shown state "1.1.7")
                        |> Expect.equal [ "1.1.7", "1.1.7", "1.1.7" ]
            ]
        , describe "the line added to the hover text"
            [ test "says there is no game data rather than blaming the reader" <|
                -- "You do not have this" about a machine that is not a game install at all is both
                -- wrong and said about every mod at once.
                \_ -> Drift.tooltip Drift.NoInstall |> Expect.equal "No game data here"
            , test "adds nothing where nothing was looked up" <|
                \_ -> Drift.tooltip Drift.Unchecked |> Expect.equal ""
            , test "names this machine's version when it differs" <|
                \_ ->
                    Drift.tooltip (Drift.Differs { local = "1.1.6", server = "1.1.7" })
                        |> Expect.equal "Local files: 1.1.6"
            , test "says plainly when the file is not here" <|
                \_ -> Drift.tooltip Drift.Absent |> Expect.equal "Local files: none"
            ]
        , describe "which rows get marked"
            [ test "only a real difference is worth marking" <|
                \_ ->
                    [ Drift.Differs { local = "1", server = "2" }, Drift.Absent ]
                        |> List.map Drift.notable
                        |> Expect.equal [ True, True ]
            , test "not knowing is not something wrong with the row" <|
                \_ ->
                    [ Drift.Same, Drift.NoInstall, Drift.Unchecked ]
                        |> List.map Drift.notable
                        |> Expect.equal [ False, False, False ]
            ]
        ]
