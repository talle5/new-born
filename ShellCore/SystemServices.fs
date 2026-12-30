module SystemServices

open System
open System.Diagnostics
open System.Globalization
open System.IO
open System.Text.Json
open System.Text.RegularExpressions
open System.Threading

type WifiStatus =
    { Enabled: bool
      Ssid: string
      SignalLabel: string }

type WifiInterface =
    { IfIndex: int
      Name: string
      Enabled: bool }

type WifiNetwork =
    { Ssid: string
      Bssid: string
      Frequency: int
      Signal: int
      SignalLabel: string
      Security: string
      Connected: bool }

type AudioStatus =
    { Percent: float
      Muted: bool }

let private volumeRegex = Regex(@"Volume:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled)

// ---------- helpers de comando ----------

let private runCommandAsync (fileName: string) (arguments: string) (timeoutMs: int) =
    task {
        try
            use cts = new CancellationTokenSource(timeoutMs)
            let psi =
                ProcessStartInfo(
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                )

            use proc = Process.Start psi
            if isNull proc then
                return None
            else
                let stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token)
                do! proc.WaitForExitAsync(cts.Token)
                let! output = stdoutTask
                return if proc.ExitCode = 0 then Some output else None
        with _ ->
            return None
    }

// ---------- helpers JSON (wifid.sock) ----------

let private tryGetProp (name: string) (el: JsonElement) : JsonElement option =
    if el.ValueKind = JsonValueKind.Object then
        match el.TryGetProperty name with
        | true, v -> Some v
        | _ -> None
    else
        None

let private tryGetArray (candidateKeys: string list) (el: JsonElement) : JsonElement array =
    if el.ValueKind = JsonValueKind.Array then
        el.EnumerateArray() |> Seq.toArray
    else
        candidateKeys
        |> List.tryPick (fun key ->
            tryGetProp key el
            |> Option.filter (fun v -> v.ValueKind = JsonValueKind.Array))
        |> Option.map (fun arr -> arr.EnumerateArray() |> Seq.toArray)
        |> Option.defaultValue [||]

let private tryGetString (name: string) (el: JsonElement) : string option =
    tryGetProp name el
    |> Option.filter (fun v -> v.ValueKind = JsonValueKind.String)
    |> Option.bind (fun v -> v.GetString() |> Option.ofObj)
    |> Option.filter (String.IsNullOrWhiteSpace >> not)

let private tryGetInt (name: string) (el: JsonElement) : int option =
    tryGetProp name el
    |> Option.bind (fun v ->
        match v.ValueKind with
        | JsonValueKind.Number ->
            match v.TryGetInt32() with
            | true, n -> Some n
            | _ -> None
        | JsonValueKind.String ->
            match Int32.TryParse(v.GetString()) with
            | true, n -> Some n
            | _ -> None
        | _ -> None)

let private tryGetBool (name: string) (el: JsonElement) : bool option =
    tryGetProp name el
    |> Option.bind (fun v ->
        match v.ValueKind with
        | JsonValueKind.True -> Some true
        | JsonValueKind.False -> Some false
        | _ -> None)

let private signalToLabel (signal: int) : string =
    if signal < 0 then
        // dBm (ex.: -50 forte, -70 bom, -85 fraco)
        if signal >= -60 then "Strong"
        elif signal >= -75 then "Good"
        else "Weak"
    else
        // Percentual (0..100)
        if signal >= 70 then "Strong"
        elif signal >= 40 then "Good"
        else "Weak"

// ---------- Wi-Fi (wifid.sock + fallback nmcli) ----------

let listWifiInterfacesAsync () =
    task {
        try
            let! interfacesEl = WifidClient.query WifidClient.WifiCommand.List
            let interfaces = tryGetArray [ "interfaces"; "data"; "items" ] interfacesEl

            return
                interfaces
                |> Array.mapi (fun i iface ->
                    let ifindex = tryGetInt "ifindex" iface |> Option.defaultValue (i + 1)
                    let name =
                        tryGetString "name" iface
                        |> Option.orElseWith (fun () -> tryGetString "ifname" iface)
                        |> Option.defaultValue $"wlan{i}"
                    let enabled =
                        tryGetBool "enabled" iface
                        |> Option.orElseWith (fun () -> tryGetBool "powered" iface)
                        |> Option.defaultValue true

                    { IfIndex = ifindex
                      Name = name
                      Enabled = enabled })
                |> Array.toList
        with _ ->
            return []
    }

let scanWifiNetworksAsync (ifindex: int) =
    task {
        try
            let! networksEl = WifidClient.query (WifidClient.WifiCommand.Scan ifindex)
            let networks = tryGetArray [ "networks"; "results"; "ssids"; "data" ] networksEl

            return
                networks
                |> Array.map (fun net ->
                    let ssid = tryGetString "ssid" net |> Option.defaultValue ""
                    let bssid = tryGetString "bssid" net |> Option.defaultValue ""
                    let frequency = tryGetInt "frequency" net |> Option.defaultValue 0
                    let signal =
                        tryGetInt "signal_dbm" net
                        |> Option.orElseWith (fun () -> tryGetInt "signal" net)
                        |> Option.orElseWith (fun () -> tryGetInt "rssi" net)
                        |> Option.defaultValue 0
                    let security =
                        tryGetString "security" net
                        |> Option.orElseWith (fun () -> tryGetString "auth" net)
                        |> Option.defaultValue "WPA2"
                    let connected =
                        tryGetBool "connected" net = Some true
                        || tryGetBool "active" net = Some true

                    { Ssid = ssid
                      Bssid = bssid
                      Frequency = frequency
                      Signal = signal
                      SignalLabel = signalToLabel signal
                      Security = security
                      Connected = connected })
                |> Array.toList
        with _ ->
            return []
    }

let getWifiStatusNmcliAsync () =
    task {
        let! radio = runCommandAsync "nmcli" "radio wifi" 1800
        match radio with
        | Some r when r.Trim().Equals("disabled", StringComparison.OrdinalIgnoreCase) ->
            return { Enabled = false; Ssid = "Wi-Fi"; SignalLabel = "Off" }
        | _ ->
            let! active = runCommandAsync "nmcli" "-t -f active,ssid,signal dev wifi" 1800
            let found =
                active
                |> Option.bind (fun output ->
                    output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    |> Array.tryPick (fun line ->
                        if not (line.StartsWith("yes:", StringComparison.Ordinal)) then
                            None
                        else
                            let parts = line.Split ':'
                            if parts.Length >= 3 then
                                let ssid = if String.IsNullOrWhiteSpace parts[1] then "Wi-Fi" else parts[1]
                                let signal =
                                    match Int32.TryParse(parts[2].Trim()) with
                                    | true, pct -> pct
                                    | _ -> 0
                                Some { Enabled = true; Ssid = ssid; SignalLabel = signalToLabel signal }
                            else
                                None))

            return found |> Option.defaultValue { Enabled = true; Ssid = "Wi-Fi"; SignalLabel = "Disconnected" }
    }

let getWifiStatusAsync () =
    task {
        try
            let! interfaces = listWifiInterfacesAsync ()
            match interfaces with
            | [] ->
                return! getWifiStatusNmcliAsync ()
            | first :: _ when not first.Enabled ->
                return { Enabled = false; Ssid = "Wi-Fi"; SignalLabel = "Off" }
            | first :: _ ->
                let! networks = scanWifiNetworksAsync first.IfIndex
                let connected =
                    networks
                    |> List.tryFind (fun n -> n.Connected)
                    |> Option.orElseWith (fun () -> List.tryHead networks)

                match connected with
                | Some net ->
                    let ssid = if String.IsNullOrWhiteSpace net.Ssid then "Wi-Fi" else net.Ssid
                    return { Enabled = true; Ssid = ssid; SignalLabel = net.SignalLabel }
                | None ->
                    return { Enabled = true; Ssid = "Wi-Fi"; SignalLabel = "Disconnected" }
        with _ ->
            return! getWifiStatusNmcliAsync ()
    }

let setWifiEnabledAsync (enabled: bool) =
    task {
        let arg = if enabled then "radio wifi on" else "radio wifi off"
        let! res = runCommandAsync "nmcli" arg 1800
        return res.IsSome
    }

// ---------- Bluetooth ----------

let getBluetoothEnabledAsync () =
    task {
        let! output = runCommandAsync "bluetoothctl" "show" 1800
        return
            match output with
            | Some txt when txt.Contains("Powered: yes", StringComparison.OrdinalIgnoreCase) -> Some true
            | Some txt when txt.Contains("Powered: no", StringComparison.OrdinalIgnoreCase) -> Some false
            | _ -> None
    }

let setBluetoothEnabledAsync (enabled: bool) =
    task {
        let arg = if enabled then "power on" else "power off"
        let! res = runCommandAsync "bluetoothctl" arg 1800
        return res.IsSome
    }

// ---------- Áudio (wpctl) ----------

let getAudioStatusAsync () =
    task {
        let! output = runCommandAsync "wpctl" "get-volume @DEFAULT_AUDIO_SINK@" 1800
        return
            output
            |> Option.bind (fun txt ->
                let m = volumeRegex.Match txt
                if not m.Success then
                    None
                else
                    match Double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture) with
                    | true, vol ->
                        let muted = txt.Contains("[MUTED]", StringComparison.OrdinalIgnoreCase)
                        Some { Percent = Math.Clamp(vol * 100.0, 0.0, 100.0); Muted = muted }
                    | _ -> None)
    }

let setVolumeAsync (percent: float) =
    task {
        let value = Math.Clamp(percent / 100.0, 0.0, 1.0).ToString("0.00", CultureInfo.InvariantCulture)
        let! _ = runCommandAsync "wpctl" $"set-volume @DEFAULT_AUDIO_SINK@ {value}" 1800
        return ()
    }

let toggleMuteAsync () =
    task {
        let! _ = runCommandAsync "wpctl" "set-mute @DEFAULT_AUDIO_SINK@ toggle" 1800
        return ()
    }

// ---------- Backlight (/tmp/wifid.sock) ----------

let tryReadBacklightPercentAsync () =
    task {
        try
            let! doc = WifidClient.query WifidClient.GetBrightness
            let mutable value = Unchecked.defaultof<JsonElement>
            let parsed =
                if doc.ValueKind = JsonValueKind.Number then
                    Some(doc.GetDouble())
                elif doc.ValueKind = JsonValueKind.Object && doc.TryGetProperty("percent", &value) && value.ValueKind = JsonValueKind.Number then
                    Some(value.GetDouble())
                else
                    None
            return parsed |> Option.map (fun p -> Math.Clamp(p, 0.0, 100.0))
        with _ ->
            return None
    }

let trySetBacklightPercentAsync (percent: float) =
    task {
        try
            let clamped = Math.Clamp(int (Math.Round percent), 0, 100)
            let! doc = WifidClient.query (WifidClient.SetBrightness clamped)
            let mutable _err = Unchecked.defaultof<JsonElement>
            if doc.ValueKind = JsonValueKind.Object && doc.TryGetProperty("error", &_err) then
                return false
            else
                return true
        with _ ->
            return false
    }
