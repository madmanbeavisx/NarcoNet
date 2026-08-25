module Update exposing (update)

{-| How the state changes. Nothing here draws or decodes.
-}

import Api
import Json.Decode as D
import Model exposing (Auth(..), Model, Remote(..))
import Msg exposing (Msg(..))
import Ports
import Screen exposing (Screen(..))
import Upload exposing (State(..))


update : Msg -> Model -> ( Model, Cmd Msg )
update msg model =
    case msg of
        Show screen ->
            ( { model | screen = screen }, Cmd.none )

        SearchChanged search ->
            ( { model | search = search }, Cmd.none )

        ModsLoaded (Ok mods) ->
            -- Asked for only once the server has answered: what to read locally is whatever files it
            -- says it read its own versions from.
            ( { model | mods = Loaded mods }, Ports.loadVersions (Api.versionPaths mods) )

        VersionsLoaded local ->
            ( { model | local = local }, Cmd.none )

        ModsLoaded (Err reason) ->
            ( { model | mods = Failed reason }, Cmd.none )

        ServerResolved server ->
            ( { model | server = server }, Cmd.none )

        Reload ->
            ( { model | mods = Loading }, Ports.loadMods )

        KeyChanged key ->
            ( { model | key = key }, Cmd.none )

        SignIn ->
            ( { model | auth = Checking }, Ports.signIn model.key )

        SignOut ->
            ( { model | auth = SignedOut Nothing, key = "", jobs = [] }, Ports.signOut )

        AuthChecked result ->
            ( { model
                | auth =
                    if result.signedIn then
                        SignedIn { durable = result.durable }

                    else
                        SignedOut result.reason

                -- Never kept once it has been offered: it lives in the system store from here.
                , key = ""
              }
            , Cmd.none
            )

        ChooseFiles ->
            ( model, Ports.chooseFiles )

        FilesPicked paths ->
            queue paths model

        UploadStaged path (Ok value) ->
            ( Model.updateJob path (staged value) model, Cmd.none )

        UploadStaged path (Err reason) ->
            ( Model.updateJob path (\job -> { job | state = Refused reason }) model, Cmd.none )

        Install path id ->
            ( Model.updateJob path (\job -> { job | state = Installing }) model
            , Ports.apply path id
            )

        UploadInstalled path (Ok value) ->
            ( Model.updateJob path (installed value) model, Ports.loadMods )

        UploadInstalled path (Err reason) ->
            ( Model.updateJob path (\job -> { job | state = Refused reason }) model, Cmd.none )

        Discard path id ->
            ( model, Ports.discard path id )

        Discarded path ->
            ( forget path model, Cmd.none )

        Forget path ->
            ( forget path model, Cmd.none )


{-| One at a time. The server refuses a second upload while one is in flight,
so the queue is the client's to hold — which is also what lets it say which
archive it is waiting on.
-}
queue : List String -> Model -> ( Model, Cmd Msg )
queue paths model =
    let
        fresh : List String
        fresh =
            List.filter (\path -> not (List.any (\job -> job.path == path) model.jobs)) paths

        jobs : List Upload.Job
        jobs =
            model.jobs ++ List.map Upload.queued fresh
    in
    ( { model | jobs = jobs, screen = Screen.Upload }
    , case ( busy model.jobs, fresh ) of
        ( False, first :: _ ) ->
            Ports.upload first

        _ ->
            Cmd.none
    )


busy : List Upload.Job -> Bool
busy jobs =
    List.any
        (\job ->
            case job.state of
                Sending ->
                    True

                Installing ->
                    True

                _ ->
                    False
        )
        jobs


staged : D.Value -> Upload.Job -> Upload.Job
staged value job =
    case D.decodeValue Upload.decodePlan value of
        Ok plan ->
            { job | state = Staged plan }

        Err error ->
            { job | state = Refused (D.errorToString error) }


installed : D.Value -> Upload.Job -> Upload.Job
installed value job =
    case D.decodeValue Upload.decodeReport value of
        Ok report ->
            { job | state = Installed report }

        Err error ->
            { job | state = Refused (D.errorToString error) }


forget : String -> Model -> Model
forget path model =
    { model | jobs = List.filter (\job -> job.path /= path) model.jobs }
