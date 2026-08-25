module Api exposing
    ( Attribution(..)
    , Kind(..)
    , Local
    , Mod
    , ModFile
    , Version
    , attributionLabel
    , decodeLocal
    , decodeMods
    , localVersion
    , versionPaths
    , kindLabel
    )

{-| The wire types, mirrored from openapi/narconet.yaml.

Kept apart from `Model` because these are the server's shapes, not ours: what
arrives is decoded here and everything downstream works on Elm values.

-}

import Dict exposing (Dict)
import Json.Decode as D
import Json.Decode.Pipeline exposing (custom, required)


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


decodeMods : D.Decoder (List Mod)
decodeMods =
    D.field "Mods" (D.list decodeMod)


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


{-| What this machine has where the server read that version, if anything.
-}
localVersion : Local -> Maybe Version -> Maybe String
localVersion local version =
    readFrom version |> Maybe.andThen (\at -> Dict.get at local.versions)
