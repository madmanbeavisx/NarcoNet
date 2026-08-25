module Incoming exposing (decode)

{-| Reads the envelope Go sends back and turns it into a `Msg`.

Its own module so `Update` never sees JSON and `Api` never sees the transport:
one knows the shapes, this knows how they arrive.

-}

import Api
import Dict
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

        "versions" ->
            -- A local read that fails leaves the list showing the server's side alone, which is what
            -- it showed before there was a local side at all.
            payload (D.map VersionsLoaded Api.decodeLocal)
                (always (VersionsLoaded { found = False, versions = Dict.empty }))

        "server" ->
            payload (D.map ServerResolved (D.nullable D.string)) (always (ServerResolved Nothing))

        "auth" ->
            authenticated

        "signIn" ->
            authenticated

        "signOut" ->
            D.succeed (AuthChecked { signedIn = False, durable = True, reason = Nothing })

        "chooseFiles" ->
            payload (D.map FilesPicked (D.list D.string)) (always (FilesPicked []))

        "filesDropped" ->
            D.field "value" (D.map FilesPicked (D.list D.string))

        "upload" ->
            tagged UploadStaged

        "apply" ->
            tagged UploadInstalled

        "discard" ->
            D.field "path" D.string |> D.map Discarded

        unknown ->
            D.succeed (ModsLoaded (Err ("the server sent a '" ++ unknown ++ "' reply this build does not know")))


{-| Signing in and checking a stored key answer the same way, because they are
the same question asked at different moments.

A failure is not an error here: being told the key is no good is the answer.

-}
authenticated : D.Decoder Msg
authenticated =
    D.oneOf
        [ D.field "error" D.string
            |> D.map (\reason -> AuthChecked { signedIn = False, durable = True, reason = Just reason })
        , D.field "value"
            (D.map3 (\signedIn durable reason -> AuthChecked { signedIn = signedIn, durable = durable, reason = reason })
                (D.oneOf [ D.field "signedIn" D.bool, D.succeed True ])
                (D.oneOf [ D.field "durable" D.bool, D.succeed True ])
                (D.maybe (D.field "reason" D.string))
            )
        ]


{-| A reply about one archive, carried back under the path it was sent as —
several are in flight and they finish in whatever order the server manages.
-}
tagged : (String -> Result String D.Value -> Msg) -> D.Decoder Msg
tagged toMsg =
    D.field "path" D.string
        |> D.andThen
            (\path ->
                D.oneOf
                    [ D.field "error" D.string |> D.map (toMsg path << Err)
                    , D.field "value" D.value |> D.map (toMsg path << Ok)
                    ]
            )


{-| Every reply is either a value or an error, so both are unwrapped here
rather than in each branch.
-}
payload : D.Decoder Msg -> (String -> Msg) -> D.Decoder Msg
payload ok failed =
    D.oneOf
        [ D.field "error" D.string |> D.map failed
        , D.field "value" ok
        ]
