module View.Format exposing (bytes, count)

{-| The two things every screen needs to say and neither should spell out
twice.
-}


{-| Sizes as a person reads them. One decimal past a megabyte, none below:
"812 KB" is a size, "812.0 KB" is a measurement.
-}
bytes : Int -> String
bytes value =
    if value >= 1024 * 1024 * 1024 then
        scaled (1024 * 1024 * 1024) value ++ " GB"

    else if value >= 1024 * 1024 then
        scaled (1024 * 1024) value ++ " MB"

    else if value >= 1024 then
        String.fromInt (value // 1024) ++ " KB"

    else
        String.fromInt value ++ " B"


scaled : Int -> Int -> String
scaled unit value =
    let
        tenths : Int
        tenths =
            value * 10 // unit
    in
    String.fromInt (tenths // 10) ++ "." ++ String.fromInt (modBy 10 tenths)


{-| Pluralised without a rule engine: the only nouns here are 'file' and 'mod'.
-}
count : Int -> String -> String
count total noun =
    String.fromInt total
        ++ " "
        ++ noun
        ++ (if total == 1 then
                ""

            else
                "s"
           )
