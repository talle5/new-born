module Desktop

open System
open System.Collections.Generic
open System.IO
open System.Text.RegularExpressions

type DesktopAppEntry =
    { Id: string
      Name: string
      ExecFile: string
      ExecArgs: string
      BadgeText: string
      AccentHex: string
      ForegroundHex: string
      IsPinned: bool
      IconPath: string option }

let private palette =
    [| "#3B82F6"
       "#10B981"
       "#F59E0B"
       "#EF4444"
       "#8B5CF6"
       "#06B6D4"
       "#EC4899"
       "#6366F1"
       "#14B8A6"
       "#F97316" |]

type private PinnedCandidate =
    { Id: string
      Name: string
      Path: string
      Args: string
      IconName: string
      Badge: string
      Accent: string
      Fg: string }

let private pinnedCandidates =
    [ { Id = "foot"; Name = "Terminal"; Path = "/usr/bin/foot"; Args = ""; IconName = "foot"; Badge = ">_"; Accent = "#262B36"; Fg = "#6EE7B7" }
      { Id = "gtk3-demo"; Name = "GTK3 Demo"; Path = "/usr/bin/gtk3-demo"; Args = ""; IconName = "gtk3-demo"; Badge = "GT"; Accent = "#4A86CF"; Fg = "#FFFFFF" }
      { Id = "ptyxis"; Name = "Ptyxis"; Path = "/usr/bin/ptyxis"; Args = ""; IconName = "org.gnome.Ptyxis"; Badge = "$_"; Accent = "#1F2937"; Fg = "#93C5FD" }
      { Id = "weston-terminal"; Name = "Weston Term"; Path = "/usr/bin/weston-terminal"; Args = ""; IconName = "utilities-terminal"; Badge = ">_"; Accent = "#334155"; Fg = "#E2E8F0" }
      { Id = "google-chrome"; Name = "Chrome"; Path = "/usr/bin/google-chrome-stable"; Args = ""; IconName = "google-chrome"; Badge = "C"; Accent = "#1A73E8"; Fg = "#FFFFFF" }
      { Id = "google-chrome-alt"; Name = "Chrome"; Path = "/usr/bin/google-chrome"; Args = ""; IconName = "google-chrome"; Badge = "C"; Accent = "#1A73E8"; Fg = "#FFFFFF" }
      { Id = "chromium"; Name = "Chromium"; Path = "/usr/bin/chromium"; Args = ""; IconName = "chromium"; Badge = "Cr"; Accent = "#4285F4"; Fg = "#FFFFFF" }
      { Id = "firefox"; Name = "Firefox"; Path = "/usr/bin/firefox"; Args = ""; IconName = "firefox"; Badge = "Fx"; Accent = "#FF7139"; Fg = "#FFFFFF" }
      { Id = "gimp"; Name = "GNU Image"; Path = "/usr/bin/gimp"; Args = ""; IconName = "gimp"; Badge = "Gi"; Accent = "#5C5543"; Fg = "#F3F4F6" }
      { Id = "code"; Name = "VS Code"; Path = "/usr/bin/code"; Args = ""; IconName = "vscode"; Badge = "VS"; Accent = "#007ACC"; Fg = "#FFFFFF" } ]

let private fieldCodeRegex = Regex(@"%[fFuUdDnNickvm]", RegexOptions.Compiled)

let private splitExec (exec: string) : string * string =
    if exec.StartsWith '"' then
        let endQuote = exec.IndexOf('"', 1)
        if endQuote > 1 then
            exec.Substring(1, endQuote - 1), exec.Substring(endQuote + 1).Trim()
        else
            exec, ""
    else
        match exec.IndexOf ' ' with
        | space when space > 0 -> exec.Substring(0, space), exec.Substring(space + 1).Trim()
        | _ -> exec, ""

let private makeBadge (name: string) : string =
    let words =
        name.Split([| ' '; '-'; '_'; '.' |], StringSplitOptions.RemoveEmptyEntries)

    if words.Length >= 2 then
        $"{Char.ToUpperInvariant(words[0][0])}{Char.ToUpperInvariant(words[1][0])}"
    elif name.Length >= 2 then
        $"{Char.ToUpperInvariant(name[0])}{Char.ToLowerInvariant(name[1])}"
    else
        name.ToUpperInvariant()

let private pickColor (key: string) : string =
    let hash =
        key |> Seq.fold (fun acc c -> acc * 31 + int c) 17

    let idx =
        if hash = Int32.MinValue then 0 else abs hash % palette.Length

    palette[idx]

/// Lê apenas as chaves da seção [Desktop Entry], mantendo a primeira ocorrência de cada chave.
let private readDesktopEntry (filePath: string) : Map<string, string> =
    let isSection (line: string) =
        line.StartsWith '[' && line.EndsWith ']'

    File.ReadLines filePath
    |> Seq.map _.Trim()
    |> Seq.filter (fun line -> line.Length > 0 && not (line.StartsWith '#'))
    |> Seq.skipWhile (fun line -> line <> "[Desktop Entry]")
    |> Seq.indexed
    |> Seq.takeWhile (fun (i, line) -> i = 0 || not (isSection line))
    |> Seq.choose (fun (_, line) ->
        match line.IndexOf '=' with
        | eq when eq > 0 ->
            Some(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim())
        | _ -> None)
    |> Seq.fold (fun acc (k, v) -> if Map.containsKey k acc then acc else Map.add k v acc) Map.empty

let parseDesktopFile (filePath: string) : DesktopAppEntry option =
    try
        let entry = readDesktopEntry filePath

        let isTrue key =
            entry
            |> Map.tryFind key
            |> Option.exists (fun v -> v.Equals("true", StringComparison.OrdinalIgnoreCase))

        let isApp =
            entry
            |> Map.tryFind "Type"
            |> Option.exists (fun v -> v.Equals("Application", StringComparison.OrdinalIgnoreCase))

        if isTrue "NoDisplay" || isTrue "Hidden" || isTrue "Terminal" || not isApp then
            None
        else
            match Map.tryFind "Name" entry, Map.tryFind "Exec" entry with
            | Some name, Some exec when not (String.IsNullOrWhiteSpace name) && not (String.IsNullOrWhiteSpace exec) ->
                let cleaned = fieldCodeRegex.Replace(exec, "").Trim()

                if String.IsNullOrWhiteSpace cleaned then
                    None
                else
                    let execFile, execArgs = splitExec cleaned

                    if String.IsNullOrWhiteSpace execFile || execFile = "env" || execFile.Contains '=' then
                        None
                    else
                        let iconPath =
                            Map.tryFind "Icon" entry
                            |> Option.bind (Xdg.resolveIconPath 64)

                        Some
                            { Id = Path.GetFileNameWithoutExtension filePath
                              Name = name
                              ExecFile = execFile
                              ExecArgs = execArgs
                              BadgeText = makeBadge name
                              AccentHex = pickColor name
                              ForegroundHex = "#FFFFFF"
                              IsPinned = false
                              IconPath = iconPath }
            | _ -> None
    with _ ->
        None

let loadInstalledApps () : DesktopAppEntry list =
    let seenExecs = HashSet<string>(StringComparer.OrdinalIgnoreCase)
    let seenNames = HashSet<string>(StringComparer.OrdinalIgnoreCase)

    let tryTake (execPath: string) (name: string) =
        let execKey = Path.GetFileName execPath
        if seenExecs.Contains execKey || seenNames.Contains name then
            false
        else
            seenExecs.Add execKey |> ignore
            seenNames.Add name |> ignore
            true

    let pinned =
        pinnedCandidates
        |> List.filter (fun item -> File.Exists item.Path)
        |> List.choose (fun item ->
            if tryTake item.Path item.Name then
                let iconPath =
                    Xdg.resolveIconPath 64 item.IconName
                    |> Option.orElseWith (fun () -> Xdg.getBestIconPath 64 item.Id)

                Some
                    { Id = item.Id
                      Name = item.Name
                      ExecFile = item.Path
                      ExecArgs = item.Args
                      BadgeText = item.Badge
                      AccentHex = item.Accent
                      ForegroundHex = item.Fg
                      IsPinned = true
                      IconPath = iconPath }
            else
                None)

    let searchDirs =
        [ Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile, ".local", "share", "applications")
          "/usr/share/applications" ]

    let discovered =
        searchDirs
        |> Seq.filter Directory.Exists
        |> Seq.collect (fun dir ->
            try
                Directory.EnumerateFiles(dir, "*.desktop")
                |> Seq.sortWith (fun a b -> String.Compare(a, b, StringComparison.OrdinalIgnoreCase))
            with _ ->
                Seq.empty)
        |> Seq.choose parseDesktopFile
        |> Seq.filter (fun entry -> tryTake entry.ExecFile entry.Name)
        |> Seq.sortWith (fun a b -> String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase))
        |> Seq.truncate 40
        |> Seq.toList

    pinned @ discovered

let readPowerStatus () : string =
    try
        let powerDir = "/sys/class/power_supply"
        if not (Directory.Exists powerDir) then
            "AC"
        else
            Directory.EnumerateDirectories powerDir
            |> Seq.filter (fun dir -> (Path.GetFileName dir).StartsWith("BAT", StringComparison.OrdinalIgnoreCase))
            |> Seq.tryPick (fun dir ->
                let capPath = Path.Combine(dir, "capacity")
                if File.Exists capPath then
                    match Int32.TryParse((File.ReadAllText capPath).Trim()) with
                    | true, pct -> Some $"{pct}%%"
                    | _ -> None
                else
                    None)
            |> Option.defaultValue "AC"
    with _ ->
        "AC"
