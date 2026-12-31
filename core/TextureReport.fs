module TextureReport

// Deterministic texture-report rows and formatting (spec 110 FR-005): the same rows drive the
// editor list and the machine-readable TSV dump.

open System
open TextureCompression

type Row =
    { Path : string
      Roles : MaterialRole list
      Width : int
      Height : int
      MipLevels : int
      Format : TextureFormat
      Revision : string
      Bytes : int64
      Bypass : BypassReason option }

let roleRank (role: MaterialRole) : int =
    match role with
    | MaterialRole.Albedo -> 0
    | MaterialRole.Emissive -> 1
    | MaterialRole.Roughness -> 2
    | MaterialRole.Metallic -> 3
    | MaterialRole.MetallicRoughness -> 4
    | MaterialRole.Normal -> 5
    | MaterialRole.Portrait -> 6
    | MaterialRole.Sky -> 7

let canonicalRoles (roles: MaterialRole list) : MaterialRole list =
    roles |> List.distinct |> List.sortBy roleRank

let roleName (role: MaterialRole) : string =
    match role with
    | MaterialRole.Albedo -> "albedo"
    | MaterialRole.Emissive -> "emissive"
    | MaterialRole.Roughness -> "roughness"
    | MaterialRole.Metallic -> "metallic"
    | MaterialRole.MetallicRoughness -> "metallic-roughness"
    | MaterialRole.Normal -> "normal"
    | MaterialRole.Portrait -> "portrait"
    | MaterialRole.Sky -> "sky"

let formatName (format: TextureFormat) : string =
    match format with
    | Bc7Srgb -> "BC7_SRGB"
    | Bc7Linear -> "BC7_LINEAR"
    | Bc5Linear -> "BC5_LINEAR"
    | Rgba8Srgb -> "RGBA8_SRGB"
    | Rgba8Linear -> "RGBA8_LINEAR"

let bypassName (bypass: BypassReason) : string =
    match bypass with
    | ExtraChannels -> "extra-channels"
    | NoMemorySaving -> "no-saving"
    | OutOfScope -> "out-of-scope"

let private rolesText (roles: MaterialRole list) : string =
    canonicalRoles roles |> List.map roleName |> String.concat ","

let private compareRows (a: Row) (b: Row) : int =
    let byPath = String.CompareOrdinal(a.Path, b.Path)
    if byPath <> 0 then byPath else
    let byRoles = String.CompareOrdinal(rolesText a.Roles, rolesText b.Roles)
    if byRoles <> 0 then byRoles else
    String.CompareOrdinal(formatName a.Format, formatName b.Format)

let sort (rows: Row list) : Row list = List.sortWith compareRows rows

let private cleanField (value: string) : string =
    value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')

let private header = "path\troles\twidth\theight\tmip_levels\tformat\trevision\tbytes\tbypass"

let private tsvRow (row: Row) : string =
    let roles = rolesText row.Roles
    let bypass = match row.Bypass with Some reason -> bypassName reason | None -> ""
    String.concat "\t"
        [ cleanField row.Path
          roles
          string row.Width
          string row.Height
          string row.MipLevels
          formatName row.Format
          row.Revision
          string row.Bytes
          bypass ]

let formatTsv (rows: Row list) : string =
    let lines = header :: [ for row in sort rows -> tsvRow row ]
    String.concat "\n" lines + "\n"

let formatLine (row: Row) : string =
    let roles = rolesText row.Roles
    let mib = float row.Bytes / (1024.0 * 1024.0)
    let bypass =
        match row.Bypass with
        | Some reason -> sprintf " | bypass=%s" (bypassName reason)
        | None -> ""
    sprintf "%s | %s | %dx%d (%d mips) | %s | %d B (%.2f MiB)%s"
        row.Path roles row.Width row.Height row.MipLevels (formatName row.Format) row.Bytes mib bypass

let formatLines (rows: Row list) : string list =
    rows |> sort |> List.map formatLine
