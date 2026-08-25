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
        , test "no install here claims nothing at all" <|
            -- The window runs from anywhere. Absent and unknown are not the same answer, and
            -- treating them alike would mark every mod as missing.
            \_ ->
                Drift.of_ { found = False, versions = Dict.empty } onServer
                    |> Expect.equal Drift.Unknown
        , test "a mod the server states no version for cannot drift" <|
            \_ ->
                Drift.of_ (install [ ( clientPath, "1.1.6" ) ]) (mod Nothing Nothing)
                    |> Expect.equal Drift.Unknown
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
                    [ Drift.Same, Drift.Unknown, Drift.Absent ]
                        |> List.map (\state -> Drift.shown state "1.1.7")
                        |> Expect.equal [ "1.1.7", "1.1.7", "1.1.7" ]
            ]
        , describe "the line added to the hover text"
            [ test "says nothing where there is no install to speak for" <|
                \_ -> Drift.tooltip Drift.Unknown |> Expect.equal ""
            , test "names this machine's version when it differs" <|
                \_ ->
                    Drift.tooltip (Drift.Differs { local = "1.1.6", server = "1.1.7" })
                        |> Expect.equal "You have 1.1.6."
            , test "says plainly when the file is not here" <|
                \_ -> Drift.tooltip Drift.Absent |> Expect.equal "You do not have this."
            ]
        ]
