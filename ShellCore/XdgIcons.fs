module Xdg

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.IO
open System.IO.Compression
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Svg.Skia
open NWayland.Protocols.XdgShell

type IconSubdir =
    { Name: string
      Size: int
      MinSize: int
      MaxSize: int
      Threshold: int
      Type: string }

type IconTheme =
    { Inherits: string list
      Directories: IconSubdir list
      BasePaths: string list }

let private extensions = [ ".svg"; ".png" ]

let private maxImageCacheEntries = 128

let private themeCache = ConcurrentDictionary<string, IconTheme>(StringComparer.Ordinal)
let private resolvedIconCache = ConcurrentDictionary<struct (string * int), string option>()
let private imageCache = ConcurrentDictionary<struct (string * int), IImage option>()

// ---------- utilitários ----------

let private split (delim: string) (value: string) =
    value.Split(delim, StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)

let private env (name: string) =
    Environment.GetEnvironmentVariable name
    |> Option.ofObj
    |> Option.filter (String.IsNullOrWhiteSpace >> not)

let private tryInt (text: string) =
    match Int32.TryParse text with
    | true, n -> Some n
    | _ -> None

// ---------- caminhos de busca ----------

let private searchPaths =
    lazy (
        let home =
            env "HOME"
            |> Option.defaultWith (fun () ->
                Environment.GetFolderPath Environment.SpecialFolder.UserProfile)
            |> Some
            |> Option.filter (String.IsNullOrEmpty >> not)

        let dataHome =
            env "XDG_DATA_HOME"
            |> Option.orElseWith (fun () ->
                home |> Option.map (fun h -> Path.Combine(h, ".local", "share")))

        let dataDirs =
            env "XDG_DATA_DIRS"
            |> Option.defaultValue "/usr/local/share:/usr/share"

        [ yield! home |> Option.map (fun h -> Path.Combine(h, ".icons")) |> Option.toList
          yield! dataHome |> Option.map (fun d -> Path.Combine(d, "icons")) |> Option.toList
          for dir in split ":" dataDirs do
              yield Path.Combine(dir, "icons")
          yield "/var/lib/flatpak/exports/share/icons"
          yield "/usr/share/pixmaps" ]
        |> List.distinct
    )

let getIconSearchPaths () : string list = searchPaths.Force()

// ---------- leitura do index.theme ----------

/// Devolve (seção, chave, valor) para cada entrada do arquivo.
let private readIni (path: string) : (string * string * string) list =
    try
        [ let mutable section = ""
          for rawLine in File.ReadLines path do
              let line = rawLine.Trim()

              if line.Length = 0 || line.StartsWith '#' then
                  ()
              elif line.StartsWith '[' then
                  let close = line.IndexOf ']'
                  if close > 1 then
                      section <- line.Substring(1, close - 1).Trim()
              else
                  let eq = line.IndexOf '='
                  if eq > 0 then
                      yield section, line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim() ]
    with
    | :? IOException
    | :? UnauthorizedAccessException -> []

let private parseSubdir (entries: (string * string * string) list) (name: string) : IconSubdir =
    let values =
        entries
        |> List.filter (fun (section, _, _) -> section = name)

    let text key =
        values |> List.tryFindBack (fun (_, k, _) -> k = key) |> Option.map (fun (_, _, v) -> v)

    let number key fallback =
        values
        |> List.choose (fun (_, k, v) -> if k = key then tryInt v else None)
        |> List.tryLast
        |> Option.defaultValue fallback

    // padrões da especificação do freedesktop
    let size = number "Size" 0

    { Name = name
      Size = size
      MinSize = number "MinSize" size
      MaxSize = number "MaxSize" size
      Threshold = number "Threshold" 2
      Type = text "Type" |> Option.defaultValue "Threshold" }

let private loadTheme (paths: string list) (name: string) : IconTheme =
    let basePaths =
        paths
        |> List.map (fun baseDir -> Path.Combine(baseDir, name))
        |> List.filter (fun dir -> File.Exists(Path.Combine(dir, "index.theme")))

    let entries =
        basePaths
        |> List.collect (fun dir -> readIni (Path.Combine(dir, "index.theme")))

    let firstList key =
        entries
        |> List.tryPick (fun (section, k, v) ->
            if section = "Icon Theme" && k = key then
                match split "," v with
                | [||] -> None
                | items -> Some (List.ofArray items)
            else
                None)
        |> Option.defaultValue []

    { Inherits = firstList "Inherits"
      Directories = firstList "Directories" |> List.map (parseSubdir entries)
      BasePaths = basePaths }

// ---------- busca de ícones ----------

let private directoryMatchesSize (subdir: IconSubdir) (targetSize: int) : bool =
    match subdir.Type with
    | "Fixed" -> subdir.Size = targetSize
    | "Scalable" -> targetSize >= subdir.MinSize && targetSize <= subdir.MaxSize
    | "Threshold" -> abs (targetSize - subdir.Size) <= subdir.Threshold
    | _ -> false

let private directorySizeDistance (subdir: IconSubdir) (targetSize: int) : int =
    match subdir.Type with
    | "Fixed" -> abs (subdir.Size - targetSize)
    | "Scalable" when targetSize < subdir.MinSize -> subdir.MinSize - targetSize
    | "Scalable" when targetSize > subdir.MaxSize -> targetSize - subdir.MaxSize
    | "Scalable" -> 0
    | "Threshold" when targetSize < subdir.Size - subdir.Threshold ->
        if subdir.MinSize > targetSize then subdir.MinSize - targetSize
        else subdir.Size - targetSize
    | "Threshold" when targetSize > subdir.Size + subdir.Threshold -> targetSize - subdir.Size
    | "Threshold" -> 0
    | _ -> Int32.MaxValue

let private findInDirectory (basePaths: string list) (subdirName: string) (icon: string) : string option =
    Seq.allPairs basePaths extensions
    |> Seq.map (fun (baseDir, ext) -> Path.Combine(baseDir, subdirName, icon + ext))
    |> Seq.tryFind File.Exists

let private lookupIcon (themeName: string) (icon: string) (targetSize: int) (paths: string list) =
    let visited = HashSet<string>(StringComparer.Ordinal)

    let rec lookup (name: string) : string option =
        if String.IsNullOrWhiteSpace name || not (visited.Add name) then
            None
        else
            let theme = themeCache.GetOrAdd(name, fun n -> loadTheme paths n)

            let find (subdir: IconSubdir) =
                findInDirectory theme.BasePaths subdir.Name icon

            // 1. tamanho exato
            let exact () =
                theme.Directories
                |> Seq.filter (fun d -> directoryMatchesSize d targetSize)
                |> Seq.tryPick find

            // 2. tamanho mais próximo (in-place em ResizeArray para evitar listas intermediárias)
            let closest () =
                let candidates = ResizeArray<struct (int * int * IconSubdir)>(theme.Directories.Length)
                let mutable order = 0
                for d in theme.Directories do
                    let distance = directorySizeDistance d targetSize
                    if distance < Int32.MaxValue then
                        candidates.Add(struct (distance, order, d))
                    order <- order + 1

                candidates.Sort(fun (struct (d1, o1, _)) (struct (d2, o2, _)) ->
                    let c = d1.CompareTo d2
                    if c <> 0 then c else o1.CompareTo o2)

                let mutable found = None
                let mutable i = 0
                while found.IsNone && i < candidates.Count do
                    let (struct (_, _, subdir)) = candidates[i]
                    found <- find subdir
                    i <- i + 1
                found

            // 3. temas herdados
            let inherited () =
                theme.Inherits |> List.tryPick lookup

            exact ()
            |> Option.orElseWith closest
            |> Option.orElseWith inherited

    lookup themeName

let resolveIconPath (size: int) (iconName: string) : string option =
    if String.IsNullOrWhiteSpace iconName then
        None
    else
        let name = iconName.Trim()

        if Path.IsPathRooted name then
            Some name |> Option.filter File.Exists
        else
            resolvedIconCache.GetOrAdd(
                struct (name, size),
                fun _ ->
                    let paths = getIconSearchPaths ()

                    lookupIcon "Adwaita" name size paths
                    |> Option.orElseWith (fun () -> lookupIcon "hicolor" name size paths)
                    |> Option.orElseWith (fun () -> findInDirectory paths "" name))

// ---------- arquivos .desktop ----------

let private readIconFromDesktopFile (desktopPath: string) : string option =
    let isSection (line: string) =
        line.StartsWith '[' && line.EndsWith ']'

    try
        File.ReadLines desktopPath
        |> Seq.map (fun line -> line.Trim())
        |> Seq.skipWhile (fun line -> line <> "[Desktop Entry]")
        |> Seq.indexed
        |> Seq.takeWhile (fun (i, line) -> i = 0 || not (isSection line))
        |> Seq.tryPick (fun (_, line) ->
            if line.StartsWith("Icon=", StringComparison.Ordinal) then
                Some (line.Substring(5).Trim())
            else
                None)
    with _ ->
        None // ignora arquivos .desktop ilegíveis

let getBestIconPath (size: int) (appId: string) : string option =
    if String.IsNullOrWhiteSpace appId then
        None
    else
        let iconName =
            getIconSearchPaths ()
            |> Seq.choose (Path.GetDirectoryName >> Option.ofObj)
            |> Seq.filter (String.IsNullOrEmpty >> not)
            |> Seq.map (fun parent -> Path.Combine(parent, "applications", appId + ".desktop"))
            |> Seq.filter File.Exists
            |> Seq.choose readIconFromDesktopFile
            |> Seq.tryFind (String.IsNullOrWhiteSpace >> not)
            |> Option.defaultValue appId

        resolveIconPath size iconName

// ---------- carregamento da imagem ----------

let private svgImage (source: SvgSource) : IImage option =
    source
    |> Option.ofObj
    |> Option.map (fun s -> SvgImage(Source = s) :> IImage)

let private decodeImage (path: string) (decodeWidth: int) : IImage option =
    try
        match Path.GetExtension(path).ToLowerInvariant() with
        | ".svg" ->
            SvgSource.Load(path, null) |> svgImage
        | ".svgz" ->
            use fs = File.OpenRead path
            use gz = new GZipStream(fs, CompressionMode.Decompress)
            use ms = new MemoryStream()
            gz.CopyTo ms
            ms.Position <- 0L
            SvgSource.LoadFromStream ms |> svgImage
        | ".png" | ".jpg" | ".jpeg" | ".webp" | ".bmp" ->
            use fs = File.OpenRead path
            Some (Bitmap.DecodeToWidth(fs, decodeWidth) :> IImage)
        | _ -> None
    with _ ->
        None

let loadIconImage (decodeWidth: int) (iconPath: string) : IImage option =
    if String.IsNullOrWhiteSpace iconPath || not (File.Exists iconPath) then
        None
    else
        let key = struct (iconPath, decodeWidth)
        match imageCache.TryGetValue key with
        | true, cached -> cached
        | false, _ ->
            let decoded = decodeImage iconPath decodeWidth
            if imageCache.Count < maxImageCacheEntries then
                imageCache.TryAdd(key, decoded) |> ignore
            decoded



type XdgPositionerState() =
    member val Width: int = 0 with get, set
    member val Height: int = 0 with get, set
    member val AnchorX: int = 0 with get, set
    member val AnchorY: int = 0 with get, set
    member val AnchorWidth: int = 0 with get, set
    member val AnchorHeight: int = 0 with get, set
    member val Anchor: XdgPositioner.AnchorEnum = XdgPositioner.AnchorEnum.None with get, set
    member val Gravity: XdgPositioner.GravityEnum = XdgPositioner.GravityEnum.None with get, set
    member val OffsetX: int = 0 with get, set
    member val OffsetY: int = 0 with get, set

    member this.ComputeRect(viewportW: int, viewportH: int) : struct (int * int * int * int) =
        let w = if this.Width > 0 then this.Width else 120
        let h = if this.Height > 0 then this.Height else 120

        let anchorPosX =
            match this.Anchor with
            | XdgPositioner.AnchorEnum.Left
            | XdgPositioner.AnchorEnum.TopLeft
            | XdgPositioner.AnchorEnum.BottomLeft -> this.AnchorX
            | XdgPositioner.AnchorEnum.Right
            | XdgPositioner.AnchorEnum.TopRight
            | XdgPositioner.AnchorEnum.BottomRight -> this.AnchorX + this.AnchorWidth
            | _ -> this.AnchorX + this.AnchorWidth / 2

        let anchorPosY =
            match this.Anchor with
            | XdgPositioner.AnchorEnum.Top
            | XdgPositioner.AnchorEnum.TopLeft
            | XdgPositioner.AnchorEnum.TopRight -> this.AnchorY
            | XdgPositioner.AnchorEnum.Bottom
            | XdgPositioner.AnchorEnum.BottomLeft
            | XdgPositioner.AnchorEnum.BottomRight -> this.AnchorY + this.AnchorHeight
            | _ -> this.AnchorY + this.AnchorHeight / 2

        let gravOffsetX =
            match this.Gravity with
            | XdgPositioner.GravityEnum.Left
            | XdgPositioner.GravityEnum.TopLeft
            | XdgPositioner.GravityEnum.BottomLeft -> -w
            | XdgPositioner.GravityEnum.Right
            | XdgPositioner.GravityEnum.TopRight
            | XdgPositioner.GravityEnum.BottomRight -> 0
            | _ -> -w / 2

        let gravOffsetY =
            match this.Gravity with
            | XdgPositioner.GravityEnum.Top
            | XdgPositioner.GravityEnum.TopLeft
            | XdgPositioner.GravityEnum.TopRight -> -h
            | XdgPositioner.GravityEnum.Bottom
            | XdgPositioner.GravityEnum.BottomLeft
            | XdgPositioner.GravityEnum.BottomRight -> 0
            | _ -> -h / 2

        let rawX = anchorPosX + gravOffsetX + this.OffsetX
        let rawY = anchorPosY + gravOffsetY + this.OffsetY

        let x =
            if viewportW > 0 then Math.Clamp(rawX, 0, Math.Max(0, viewportW - w)) else rawX

        let y =
            if viewportH > 0 then Math.Clamp(rawY, 0, Math.Max(0, viewportH - h)) else rawY

        struct (x, y, w, h)