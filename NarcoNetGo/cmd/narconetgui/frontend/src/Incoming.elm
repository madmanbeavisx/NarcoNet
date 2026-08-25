module Incoming exposing (decode)

{-| Reads the envelope Go sends back and turns it into a `Msg`.

Its own module so `Update` never sees JSON and `Api` never sees the transport:
one knows the shapes, this knows how they arrive.

-}

import Api
import Json.Decode as D
import Msg exposing (Msg(..))


{-| Anything unrecognised becomes a failed load rather than a silence. A reply
this build cannot read is a bug worth seeing, not one to sit behind a spinner.
-}
decode : D.Value -> Msg
decode value =
    case D.decodeValue envelope value of
        Ok msg ->
            msg

        Err error ->
            ModsLoaded (Err (D.errorToString error))


envelope : D.Decoder Msg
envelope =
    D.field "reply" D.string |> D.andThen body


body : String -> D.Decoder Msg
body reply =
    case reply of
        "mods" ->
            payload (D.map (ModsLoaded << Ok) Api.decodeMods) (ModsLoaded << Err)

        "server" ->
            payload (D.map ServerResolved (D.nullable D.string)) (always (ServerResolved Nothing))

        unknown ->
            D.succeed (ModsLoaded (Err ("the server sent a '" ++ unknown ++ "' reply this build does not know")))


{-| Every reply is either a value or an error, so both are unwrapped here
rather than in each branch.
-}
payload : D.Decoder Msg -> (String -> Msg) -> D.Decoder Msg
payload ok failed =
    D.oneOf
        [ D.field "error" D.string |> D.map failed
        , D.field "value" ok
        ]
