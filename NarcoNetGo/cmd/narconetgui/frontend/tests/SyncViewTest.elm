module SyncViewTest exposing (suite)

{-| What the sync screen says before a run, which is the one thing on it a
player reads when nothing is working.
-}

import Api
import Model exposing (Remote(..))
import Msg
import Test exposing (Test, describe, test)
import Test.Html.Query as Query
import Test.Html.Selector exposing (tag, text)
import View.Sync


{-| An install the window is sitting inside, with the server in whatever state.
-}
inside : Remote (List Api.Mod) -> Model.Model
inside mods =
    let
        model : Model.Model
        model =
            Model.init

        servers : Model.Model
        servers =
            { model | servers = { installFound = True, root = "C:\\spt", servers = [], chosen = "s", pinned = False, reason = "" } }
    in
    { servers | mods = mods }


rendered : Model.Model -> Query.Single Msg.Msg
rendered model =
    View.Sync.view model |> Query.fromHtml


suite : Test
suite =
    describe "the sync screen before a run"
        [ test "an install the server cannot be reached from is not called empty" <|
            -- The versions read off disk arrive only after the server has said which files to read,
            -- so judging the install by them told a player inside a perfectly good one that they
            -- were not in one.
            \_ ->
                rendered (inside (Failed "no route to host"))
                    |> Query.hasNot [ text "No game data here" ]
        , test "a server that has not answered says so, and why" <|
            \_ ->
                rendered (inside (Failed "no route to host"))
                    |> Query.has [ text "Not connected to the server", text "no route to host" ]
        , test "and offers another try, as the mod list does" <|
            \_ ->
                rendered (inside (Failed "no route to host"))
                    |> Query.find [ tag "button" ]
                    |> Query.has [ text "Try again" ]
        , test "a reachable server offers the run instead" <|
            \_ ->
                rendered (inside (Loaded []))
                    |> Query.has [ text "Check for changes" ]
        , test "somewhere that is not a game install is still called empty" <|
            -- The message is right for the case it was written for, which is the one where there is
            -- nothing to sync and never will be.
            \_ ->
                View.Sync.view Model.init
                    |> Query.fromHtml
                    |> Query.has [ text "No game data here" ]
        ]
