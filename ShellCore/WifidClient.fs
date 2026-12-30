module WifidClient

open System
open System.IO
open System.Net.Sockets
open System.Text.Json

type WifiCommand =
    | List
    | Scan of ifindex: int
    | GetBrightness
    | SetBrightness of percent: int

let private writeCommandLine (ms: MemoryStream) (command: WifiCommand) : int =
    ms.SetLength 0L
    using (new Utf8JsonWriter(ms)) (fun writer ->
        writer.WriteStartObject()
        match command with
        | List ->
            writer.WriteString("cmd", "list")
        | Scan ifindex ->
            writer.WriteString("cmd", "scan")
            writer.WriteNumber("ifindex", ifindex)
        | GetBrightness ->
            writer.WriteString("cmd", "get_brightness")
        | SetBrightness percent ->
            writer.WriteString("cmd", "set_brightness")
            writer.WriteNumber("percent", percent)
        writer.WriteEndObject())
    ms.WriteByte(byte '\n')
    int ms.Length

let query (command: WifiCommand) =
    task {
        use socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
        do! socket.ConnectAsync(UnixDomainSocketEndPoint "/tmp/wifid.sock")

        use stream = new NetworkStream(socket)
        use ms = new MemoryStream(128)
        let len = writeCommandLine ms command
        do! stream.WriteAsync(ms.GetBuffer().AsMemory(0, len))
        do! stream.FlushAsync()

        use reader = new StreamReader(stream)
        let! line = reader.ReadLineAsync()
        return JsonDocument.Parse(line).RootElement.Clone()
    }
