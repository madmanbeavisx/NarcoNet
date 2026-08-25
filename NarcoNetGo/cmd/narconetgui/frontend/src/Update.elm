module Update exposing (update)

{-| How the state changes. Nothing here draws or decodes.
-}

import Model exposing (Model, Remote(..))
import Msg exposing (Msg(..))
import Ports


update : Msg -> Model -> ( Model, Cmd Msg )
update msg model =
    case msg of
        Show screen ->
            ( { model | screen = screen }, Cmd.none )

        SearchChanged search ->
            ( { model | search = search }, Cmd.none )

        ModsLoaded (Ok mods) ->
            ( { model | mods = Loaded mods }, Cmd.none )

        ModsLoaded (Err reason) ->
            ( { model | mods = Failed reason }, Cmd.none )

        ServerResolved server ->
            ( { model | server = server }, Cmd.none )

        Reload ->
            ( { model | mods = Loading }, Ports.loadMods )
