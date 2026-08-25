module FormatTest exposing (suite)

{-| Sizes and counts, which every screen shows and nothing else checks.
-}

import Expect
import Test exposing (Test, describe, test)
import View.Format as Format


suite : Test
suite =
    describe "View.Format"
        [ describe "bytes"
            [ test "below a kilobyte, in bytes" <|
                \_ -> Format.bytes 512 |> Expect.equal "512 B"
            , test "kilobytes carry no decimal" <|
                -- "812 KB" is a size; "812.0 KB" is a measurement.
                \_ -> Format.bytes 831488 |> Expect.equal "812 KB"
            , test "megabytes carry one" <|
                \_ -> Format.bytes 1572864 |> Expect.equal "1.5 MB"
            , test "gigabytes carry one" <|
                \_ -> Format.bytes 1610612736 |> Expect.equal "1.5 GB"
            , test "the boundary reads as the larger unit" <|
                \_ -> Format.bytes 1048576 |> Expect.equal "1.0 MB"
            , test "nothing is nothing rather than blank" <|
                \_ -> Format.bytes 0 |> Expect.equal "0 B"
            ]
        , describe "count"
            [ test "one is singular" <|
                \_ -> Format.count 1 "file" |> Expect.equal "1 file"
            , test "more than one is not" <|
                \_ -> Format.count 24 "file" |> Expect.equal "24 files"
            , test "none is plural, as English has it" <|
                \_ -> Format.count 0 "mod" |> Expect.equal "0 mods"
            ]
        ]
