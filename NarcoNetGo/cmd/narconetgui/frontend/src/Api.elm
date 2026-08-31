module Api exposing
    ( Attribution(..)
    , Choice
    , Kind(..)
    , Local
    , Mod
    , ModFile
    , Version
    , attributionLabel
    , Candidate
    , Inventory
    , Plugin
    , System
    , decodeChoice
    , decodeSystem
    , decodeLocal
    , decodeInventory
    , versionPaths
    , kindLabel
    )

{-| The wire types, mirrored from openapi/narconet.yaml.

Kept apart from `Model` because these are the server's shapes, not ours: what
arrives is decoded here and everything downstream works on Elm values.

-}

import Dict exposing (Dict)
import Json.Decode as D
import Json.Decode.Pipeline exposing (custom, optional, required)


{-| Which side loads a mod, and so what a change to it needs restarting.
-}
type Kind
    = Client
    | Server
    | Mixed
    | Unattributed


{-| How much of what the server claims is known rather than worked out.

A list that mixes the two without saying which invites trusting the wrong
half, so it is shown.

-}
type Attribution
    = Recorded
    | Inferred
    | Partial


type alias ModFile =
    { path : String
    , size : Int
    }


{-| A version and the file it was read from. Paired, because "client" and
"server" name a side rather than a place, and the number alone gives a reader
nothing to go and check.
-}
type alias Version =
    { number : String
    , path : Maybe String
    }


type alias Mod =
    { id : String
    , name : String
    , clientVersion : Maybe Version
    , serverVersion : Maybe Version
    , kind : Kind
    , attribution : Attribution
    , size : Int
    , files : List ModFile
    }


{-| One BepInEx plugin the server serves, by the GUID a dependent names it with.

Flat rather than grouped under a mod: a mod is a grouping for a person to read,
where BepInEx resolves plugins, and one folder can hold several of them.

-}
type alias Plugin =
    { guid : String
    , version : String
    , path : String
    }


{-| What the server serves, both ways of counting it.
-}
type alias Inventory =
    { mods : List Mod
    , plugins : List Plugin
    }


decodeInventory : D.Decoder Inventory
decodeInventory =
    D.succeed Inventory
        |> required "Mods" (D.list decodeMod)
        -- Optional: a server too old to say which plugins it serves simply says nothing about it.
        |> optional "Plugins" (D.list decodePlugin) []


decodePlugin : D.Decoder Plugin
decodePlugin =
    D.succeed Plugin
        |> required "Guid" D.string
        |> required "Version" D.string
        |> required "Path" D.string


decodeMod : D.Decoder Mod
decodeMod =
    D.succeed Mod
        |> required "Id" D.string
        |> required "Name" D.string
        |> custom (decodeVersion "ClientVersion" "ClientVersionPath")
        |> custom (decodeVersion "ServerVersion" "ServerVersionPath")
        |> required "Kind" decodeKind
        |> required "Attribution" decodeAttribution
        |> required "Size" D.int
        |> required "Files" (D.list decodeFile)


{-| The path is read leniently: a server old enough not to send it still
reports a version, and a version with nowhere to point at is worth more than
no version at all.
-}
decodeVersion : String -> String -> D.Decoder (Maybe Version)
decodeVersion numberField pathField =
    D.map2 (\number path -> Maybe.map (\found -> Version found path) number)
        (D.field numberField (D.nullable D.string))
        (D.maybe (D.field pathField (D.nullable D.string)) |> D.map (Maybe.andThen identity))


decodeFile : D.Decoder ModFile
decodeFile =
    D.succeed ModFile
        |> required "Path" D.string
        |> required "Size" D.int


{-| An unknown value is not a decode failure: a newer server may name a kind
this build has never heard of, and one odd badge beats an empty screen.
-}
decodeKind : D.Decoder Kind
decodeKind =
    D.string
        |> D.map
            (\raw ->
                case raw of
                    "client" ->
                        Client

                    "server" ->
                        Server

                    "mixed" ->
                        Mixed

                    _ ->
                        Unattributed
            )


decodeAttribution : D.Decoder Attribution
decodeAttribution =
    D.string
        |> D.map
            (\raw ->
                case raw of
                    "recorded" ->
                        Recorded

                    "partial" ->
                        Partial

                    _ ->
                        Inferred
            )


kindLabel : Kind -> String
kindLabel kind =
    case kind of
        Client ->
            "client"

        Server ->
            "server"

        Mixed ->
            "mixed"

        Unattributed ->
            "other"


{-| Only says something when there is something to say: a mod NarcoNet
installed itself needs no caveat.
-}
attributionLabel : Attribution -> Maybe String
attributionLabel attribution =
    case attribution of
        Recorded ->
            Nothing

        Inferred ->
            Just "inferred"

        Partial ->
            Just "partly inferred"


{-| What this machine has, against what the server holds.

`found` is whether there is an install here at all. Run from anywhere else
there is nothing to compare against, and a window that said "you do not have
this" would be inventing an answer — so absence and ignorance are kept apart.
-}
type alias Local =
    { found : Bool
    , versions : Dict String String
    }


decodeLocal : D.Decoder Local
decodeLocal =
    D.succeed Local
        |> required "found" D.bool
        |> required "versions" (D.dict D.string)


{-| Every file a version was read from, which is what the local side has to be
asked about.
-}
versionPaths : List Mod -> List String
versionPaths mods =
    List.concatMap (\mod -> List.filterMap identity [ readFrom mod.clientVersion, readFrom mod.serverVersion ]) mods


readFrom : Maybe Version -> Maybe String
readFrom =
    Maybe.andThen .path



{-| One server this window could look at.
-}
type alias Candidate =
    { id : String
    , name : String
    , label : String
    , url : String
    }


{-| Which servers there are, and which is settled.

`pinned` means a flag or the config file decided — what a per-server shortcut
creates. The window shows it and does not offer a choice, because overriding
what the shortcut said would make the shortcut a lie.

-}
type alias Choice =
    { installFound : Bool
    , root : String
    , servers : List Candidate
    , chosen : String
    , pinned : Bool
    , reason : String
    }


decodeChoice : D.Decoder Choice
decodeChoice =
    D.succeed Choice
        |> required "installFound" D.bool
        |> optional "root" D.string ""
        |> optional "servers" (D.list decodeCandidate) []
        |> optional "chosen" D.string ""
        |> optional "pinned" D.bool False
        |> optional "reason" D.string ""


decodeCandidate : D.Decoder Candidate
decodeCandidate =
    D.succeed Candidate
        |> required "id" D.string
        |> optional "name" D.string ""
        |> required "label" D.string
        |> optional "url" D.string ""


{-| What both ends report about themselves.

The server's half is what it says, not what this end works out: the checks an
upload goes through are made against these values, so showing anything else
would be showing a second opinion.

-}
type alias System =
    { clientVersion : String
    , installFound : Bool
    , installRoot : String
    , server : String
    , modVersion : String
    , sptVersion : String
    , pathCasing : String
    , uploadRoots : List String
    , reason : String
    }


decodeSystem : D.Decoder System
decodeSystem =
    D.succeed System
        |> optional "clientVersion" D.string ""
        |> optional "installFound" D.bool False
        |> optional "installRoot" D.string ""
        |> optional "server" D.string ""
        |> optional "modVersion" D.string ""
        |> optional "sptVersion" D.string ""
        |> optional "pathCasing" D.string ""
        |> optional "uploadRoots" (D.list D.string) []
        |> optional "reason" D.string ""
