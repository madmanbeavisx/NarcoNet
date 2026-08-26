module ModelTest exposing (suite)

{-| Searching and the job queue: the two places `Model` decides something
rather than merely holding it.
-}

import Api exposing (Attribution(..), Kind(..))
import Expect
import Model exposing (Remote(..))
import Test exposing (Test, describe, test)
import Upload exposing (State(..))


mod : String -> List String -> Api.Mod
mod name files =
    { id = name
    , name = name
    , clientVersion = Nothing
    , serverVersion = Nothing
    , kind = Client
    , attribution = Inferred
    , size = 0
    , files = List.map (\path -> { path = path, size = 0 }) files
    }


loaded : String -> Model.Model
loaded search =
    { init
        | mods = Loaded [ mod "SAIN" [ "BepInEx/plugins/SAIN/SAIN.dll" ], mod "Fika" [ "BepInEx/plugins/Fika/x.dll" ] ]
        , search = search
    }


init : Model.Model
init =
    Model.init


names : Model.Model -> List String
names model =
    Model.visibleMods model |> List.map .name


suite : Test
suite =
    describe "Model"
        [ describe "visibleMods"
            [ test "an empty search shows everything" <|
                \_ -> names (loaded "") |> Expect.equal [ "SAIN", "Fika" ]
            , test "matches a name whatever its case" <|
                \_ -> names (loaded "sain") |> Expect.equal [ "SAIN" ]
            , test "matches a file, which is half of why anyone searches" <|
                \_ -> names (loaded "Fika/x.dll") |> Expect.equal [ "Fika" ]
            , test "matching nothing shows nothing rather than everything" <|
                \_ -> names (loaded "nothing-like-this") |> Expect.equal []
            , test "whitespace is not a search" <|
                \_ -> names (loaded "   ") |> Expect.equal [ "SAIN", "Fika" ]
            , test "nothing is visible before the list arrives" <|
                \_ -> names init |> Expect.equal []
            ]
        , describe "updateJob"
            [ test "changes the one job it names" <|
                \_ ->
                    { init | jobs = [ Upload.queued "/a.zip", Upload.queued "/b.zip" ] }
                        |> Model.updateJob "/b.zip" (\job -> { job | state = Refused "no" })
                        |> .jobs
                        -- Queued jobs start out being checked locally; only the named one moves.
                        |> List.map (\job -> ( job.name, job.state == Inspecting ))
                        |> Expect.equal [ ( "a.zip", True ), ( "b.zip", False ) ]
            , test "a reply for a job that is gone changes nothing" <|
                -- Replies arrive after the admin may have cleared the card.
                \_ ->
                    { init | jobs = [ Upload.queued "/a.zip" ] }
                        |> Model.updateJob "/gone.zip" (\job -> { job | state = Refused "no" })
                        |> .jobs
                        |> List.length
                        |> Expect.equal 1
            ]
        ]
