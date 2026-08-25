module Api exposing
    ( Attribution(..)
    , Kind(..)
    , Mod
    , ModFile
    , attributionLabel
    , decodeMods
    , kindLabel
    )

{-| The wire types, mirrored from openapi/narconet.yaml.

Kept apart from `Model` because these are the server's shapes, not ours: what
arrives is decoded here and everything downstream works on Elm values.

-}

import Json.Decode as D
import Json.Decode.Pipeline exposing (required)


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


type alias Mod =
    { id : String
    , name : String
    , clientVersion : Maybe String
    , serverVersion : Maybe String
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
        |> required "ClientVersion" (D.nullable D.string)
        |> required "ServerVersion" (D.nullable D.string)
        |> required "Kind" decodeKind
        |> required "Attribution" decodeAttribution
        |> required "Size" D.int
        |> required "Files" (D.list decodeFile)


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
