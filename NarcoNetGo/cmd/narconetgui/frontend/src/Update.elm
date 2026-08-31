module Update exposing (update)

{-| How the state changes. Nothing here draws or decodes.
-}

import Api
import Drawer
import Json.Decode as D
import Model exposing (Auth(..), Model, Remote(..))
import Msg exposing (Msg(..))
import Ports
import Screen exposing (Screen(..))
import Sync
import Upload exposing (State(..))


update : Msg -> Model -> ( Model, Cmd Msg )
update msg model =
    case msg of
        Show screen ->
            -- Choosing from the menu closes it: it covers the thing that was just chosen.
            ( { model | screen = screen, menu = False }, Cmd.none )

        ToggleMenu ->
            ( { model | menu = not model.menu }, Cmd.none )

        GoToScreen wanted ->
            -- The panel closes with it. Where the menu is shown the panel covers the whole page, so
            -- leaving it open would mean picking a screen and still looking at the panel — and having
            -- to go back into the menu to dismiss it.
            ( { model | screen = wanted, drawer = Drawer.Closed, menu = False }, Cmd.none )

        GoToPanel wanted ->
            -- Opened, not toggled. Picking a destination twice is not a way of asking to leave it.
            ( { model | drawer = wanted, menu = False }, Cmd.none )

        SearchChanged search ->
            ( { model | search = search }, Cmd.none )

        ModsLoaded (Ok inventory) ->
            -- Asked for only once the server has answered: what to read locally is whatever files it
            -- says it read its own versions from.
            ( { model | mods = Loaded inventory.mods, plugins = inventory.plugins }
            , Ports.loadVersions (Api.versionPaths inventory.mods)
            )

        VersionsLoaded local ->
            ( { model | local = local }, Cmd.none )

        SystemLoaded system ->
            ( { model | system = Just system }, Cmd.none )

        ServersLoaded choice ->
            settled choice model

        ReloadServers ->
            ( { model | shortcut = Model.NoOffer }, Ports.loadServers )

        ChooseServer id ->
            ( model, Ports.chooseServer id )

        MakeShortcut ->
            ( model, Ports.makeShortcut model.servers.chosen )

        ShortcutOffered say ->
            ( { model | shortcut = Model.Offered say }, Cmd.none )

        ShortcutMade (Ok path) ->
            ( { model | shortcut = Model.Made path }, Cmd.none )

        ShortcutMade (Err reason) ->
            ( { model | shortcut = Model.NotMade reason }, Cmd.none )

        DismissShortcut ->
            ( { model | shortcut = Model.NoOffer }, Cmd.none )

        StartSync ->
            ( { model | sync = Sync.Running, syncLog = [], plan = Nothing, screen = Screen.Sync }, Ports.startSync )

        SyncEvent event ->
            ( arrived event model, Cmd.none )

        AnswerSync proceed enforcedOnly ->
            ( { model | sync = Sync.Running }
            , Ports.answerSync proceed enforcedOnly model.keepDeleted
            )

        KeepDeletedChanged keep ->
            ( { model | keepDeleted = keep }, Cmd.none )

        SyncFinished (Ok ()) ->
            -- What actually changed came in the result event; this only says the run is over. A run
            -- that finishes without one found nothing to do — the comparison it made is the only
            -- thing entitled to say this install is in step, so that is where the claim comes from.
            ( { model
                | sync =
                    if model.sync == Sync.Running then
                        Sync.InStep

                    else
                        model.sync
              }
            , Cmd.batch [ Ports.loadMods, Ports.resolveServer ]
            )

        SyncFinished (Err reason) ->
            ( { model | sync = Sync.Stopped reason }, Cmd.none )

        ToggleDrawer wanted ->
            -- The same button closes what it opened, so a second press is always the way back.
            ( { model
                | menu = False
                , drawer =
                    if model.drawer == wanted then
                        Drawer.Closed

                    else
                        wanted
              }
            , Cmd.none
            )

        ClearSync ->
            ( { model | sync = Sync.Idle, syncLog = [] }, Cmd.none )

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

        UploadProgressed held ->
            ( Model.updateJob held.path (\job -> { job | progress = Just held }) model, Cmd.none )

        Preflighted path (Ok value) ->
            preflighted path value model

        Preflighted path (Err _) ->
            -- The check is a courtesy; the server's is the one that counts. A check that could not
            -- run must not stop an upload that would have been fine. It leaves `read` false, so
            -- nothing is said about what any archive in the queue depends on.
            pump (Model.updateJob path (\job -> { job | state = Checked, progress = Nothing }) model)

        UploadStaged path (Ok value) ->
            pump (Model.updateJob path (staged value) model)

        UploadStaged path (Err reason) ->
            pump (Model.updateJob path (\job -> { job | state = Refused reason }) model)

        Install path id ->
            ( Model.updateJob path (\job -> { job | state = Installing }) model
            , Ports.apply path id
            )

        UploadInstalled path (Ok value) ->
            let
                ( next, started ) =
                    pump (Model.updateJob path (installed value) model)
            in
            ( next, Cmd.batch [ Ports.loadMods, started ] )

        UploadInstalled path (Err reason) ->
            pump (Model.updateJob path (\job -> { job | state = Refused reason }) model)

        Discard path id ->
            ( model, Ports.discard path id )

        Discarded path ->
            pump (forget path model)

        Forget path ->
            pump (forget path model)


{-| A settled server is what everything else waits on: the mod list is the
server's, and the local comparison is against it.
-}
settled : Api.Choice -> Model -> ( Model, Cmd Msg )
settled choice model =
    let
        next : Model
        next =
            { model | servers = choice }
    in
    if String.isEmpty choice.chosen then
        -- Nothing has decided, so ask before fetching anything that depends on the answer.
        ( { next | screen = Screen.Servers }, Cmd.none )

    else if choice.chosen /= model.servers.chosen then
        ( next
        , Cmd.batch
            [ Ports.loadMods
            , Ports.resolveServer
            , Ports.loadSystem
            , Ports.checkAuth
            , if choice.pinned then
                Cmd.none

              else
                Ports.shortcutFor choice.chosen
            ]
        )

    else
        ( next, Cmd.none )


{-| Where a run has got to, from what it just said.
-}
arrived : Sync.Event -> Model -> Model
arrived event model =
    case event of
        Sync.Stated fact ->
            -- Replaced rather than appended when a run restates one, so a second run does not leave
            -- two answers to the same question on screen.
            { model | syncFacts = restate fact model.syncFacts }

        Sync.Said note ->
            if String.isEmpty note.text then
                model

            else
                { model | syncLog = model.syncLog ++ [ note ] }

        Sync.Planned plan ->
            -- Kept rather than shown: the plan arrives before the run is ready to be answered, and
            -- a window asking early would take an answer nothing is waiting for.
            { model | plan = Just plan }

        Sync.Asking ->
            case model.plan of
                Just plan ->
                    { model | sync = Sync.Confirming plan }

                Nothing ->
                    model

        Sync.Progressed progress ->
            { model | sync = Sync.Applying progress }

        Sync.Finished result ->
            { model | sync = Sync.Done result }



restate : Sync.Fact -> List Sync.Fact -> List Sync.Fact
restate fact facts =
    if List.any (\held -> held.label == fact.label) facts then
        List.map
            (\held ->
                if held.label == fact.label then
                    fact

                else
                    held
            )
            facts

    else
        facts ++ [ fact ]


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
    pump { model | jobs = jobs, screen = Screen.Upload }


{-| Start the next archive in line, if there is one and nothing is on its way.

Every step that ends an archive's turn goes through here, so a queue of several
drains on its own instead of stopping after the first.

-}
pump : Model -> ( Model, Cmd Msg )
pump model =
    case Upload.next model.jobs of
        Just (Upload.Read path) ->
            ( Model.updateJob path (\job -> { job | state = Inspecting, progress = Nothing }) model
            , Ports.preflight path
            )

        Just (Upload.Send path) ->
            ( Model.updateJob path (\job -> { job | state = Sending, progress = Nothing }) model
            , Ports.upload path
            )

        Nothing ->
            ( model, Cmd.none )


{-| What the local check found.

Refused here only when it found something certain: an assembly the server would
not load. Anything less — an archive this build cannot read, a server that will
not say what it runs — goes up and is judged there, where the answer is
authoritative anyway.

-}
preflighted : String -> D.Value -> Model -> ( Model, Cmd Msg )
preflighted path value model =
    case D.decodeValue Upload.decodePreflight value of
        Ok found ->
            pump (Model.updateJob path (checked found) model)

        Err _ ->
            pump (Model.updateJob path (\job -> { job | state = Checked, progress = Nothing }) model)


{-| What the local check found, kept whatever the verdict.

A refused archive still says what it holds: it may be the one providing what
another in the same drop is asking for, and it can be cleared and replaced
without the rest of the queue forgetting.

-}
checked : Upload.Preflight -> Upload.Job -> Upload.Job
checked found job =
    let
        noted : Upload.Job
        noted =
            { job
                | progress = Nothing
                , read = found.read
                , provides = found.provides
                , requires = found.requires
            }
    in
    case ( found.checked, found.refused, found.incompatible ) of
        ( True, first :: rest, _ ) ->
            -- The whole archive would be turned away, so there is nothing to weigh file by file: it
            -- is in the wrong place for this server entirely.
            { noted | state = Refused (misplaced (first :: rest)) }

        ( True, [], first :: rest ) ->
            { noted | state = Refused (refusal (first :: rest)) }

        _ ->
            { noted | state = Checked }


misplaced : List Upload.Incompatible -> String
misplaced entries =
    "Not uploaded — this server would refuse the archive:\n"
        ++ String.join "\n" (List.map (\entry -> entry.path ++ " " ++ entry.reason) (List.take 20 entries))
        ++ (if List.length entries > 20 then
                "\n… and " ++ String.fromInt (List.length entries - 20) ++ " more"

            else
                ""
           )


refusal : List Upload.Incompatible -> String
refusal entries =
    "Not uploaded — this server could not load it:\n"
        ++ String.join "\n" (List.map (\entry -> entry.path ++ " " ++ entry.reason) entries)


staged : D.Value -> Upload.Job -> Upload.Job
staged value job =
    case D.decodeValue Upload.decodePlan value of
        Ok plan ->
            { job | state = Staged plan, progress = Nothing }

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
