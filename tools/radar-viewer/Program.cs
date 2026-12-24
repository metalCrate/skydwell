using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace RadarViewer;

internal static class Program
{
    private const int DefaultPort = 5045;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static async Task<int> Main(string[] args)
    {
        int port = DefaultPort;
        bool smoke = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--smoke":
                    smoke = true;
                    break;
                case "--port":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
                        port is < 1 or > 65535)
                    {
                        Console.Error.WriteLine("Usage: RadarViewer [--port 5045] [--smoke]");
                        return 2;
                    }

                    break;
                case "--help":
                case "-h":
                    PrintHelp();
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    PrintHelp();
                    return 2;
            }
        }

        if (smoke)
        {
            return RunSmoke();
        }

        try
        {
            await ServeAsync(port);
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (SocketException ex)
        {
            Console.Error.WriteLine($"Could not listen on http://127.0.0.1:{port}/: {ex.Message}");
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Skydwell standalone radar viewer (tools/radar-viewer)");
        Console.WriteLine();
        Console.WriteLine("  dotnet run --project tools/radar-viewer -c Release");
        Console.WriteLine("  dotnet run --project tools/radar-viewer -c Release -- --port 5050");
        Console.WriteLine("  dotnet run --project tools/radar-viewer -c Release -- --smoke");
        Console.WriteLine();
        Console.WriteLine("The viewer runs its own synthetic air picture and calls public SimCore radar");
        Console.WriteLine("kernels. It does not attach to or modify SimWorld, SimCli or configs.");
    }

    private static async Task ServeAsync(int port)
    {
        string htmlPath = ResolveIndexPath();
        byte[] html = File.ReadAllBytes(htmlPath);
        var state = new RadarServerState();

        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };

        Console.WriteLine($"Skydwell Radar Viewer running at http://127.0.0.1:{port}/");
        Console.WriteLine("Presets: aesa (electronic TWS) and mechanical (single-bar MSA).");
        Console.WriteLine("Press Ctrl+C to stop.");

        while (!cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            _ = Task.Run(() => HandleClient(client, state, html), CancellationToken.None);
        }
    }

    private static string ResolveIndexPath()
    {
        string inOutput = Path.Combine(AppContext.BaseDirectory, "index.html");
        if (File.Exists(inOutput))
        {
            return inOutput;
        }

        string inProject = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "index.html");
        if (File.Exists(inProject))
        {
            return Path.GetFullPath(inProject);
        }

        string inCwd = Path.Combine(Directory.GetCurrentDirectory(), "tools", "radar-viewer", "index.html");
        if (File.Exists(inCwd))
        {
            return inCwd;
        }

        throw new FileNotFoundException("Could not locate tools/radar-viewer/index.html. Build or run from the repository.");
    }

    private static async Task HandleClient(TcpClient client, RadarServerState state, byte[] html)
    {
        using (client)
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                stream.ReadTimeout = 5000;
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
                string? requestLine = await reader.ReadLineAsync();
                if (string.IsNullOrEmpty(requestLine))
                {
                    return;
                }

                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                {
                }

                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2 || !string.Equals(parts[0], "GET", StringComparison.Ordinal))
                {
                    await WriteResponseAsync(stream, "405 Method Not Allowed", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"GET only\"}"));
                    return;
                }

                string rawTarget = parts[1];
                int queryIndex = rawTarget.IndexOf('?');
                string path = queryIndex >= 0 ? rawTarget[..queryIndex] : rawTarget;
                string query = queryIndex >= 0 ? rawTarget[(queryIndex + 1)..] : string.Empty;

                if (path == "/" || path == "/index.html")
                {
                    await WriteResponseAsync(stream, "200 OK", "text/html; charset=utf-8", html);
                    return;
                }

                if (path == "/favicon.ico")
                {
                    await WriteResponseAsync(stream, "204 No Content", "image/x-icon", Array.Empty<byte>());
                    return;
                }

                if (path == "/api/health")
                {
                    byte[] health = Encoding.UTF8.GetBytes("{\"ok\":true,\"viewer\":\"radar-viewer\",\"modes\":[\"aesa\",\"mechanical\"]}");
                    await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", health);
                    return;
                }

                if (path == "/api/frame")
                {
                    Dictionary<string, string> qs = ParseQuery(query);
                    bool advance = !qs.TryGetValue("advance", out string? advanceParam) || advanceParam is "1" or "true";
                    string json;
                    lock (state.Gate)
                    {
                        RadarDemoSim sim = state.Sim;
                        if (advance && sim.Playing)
                        {
                            sim.StepFrame();
                        }

                        RadarFrameDto frame = sim.BuildFrame();
                        json = JsonSerializer.Serialize(frame, JsonOptions);
                    }

                    await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                    return;
                }

                if (path == "/api/control")
                {
                    Dictionary<string, string> qs = ParseQuery(query);
                    byte[] ok = Encoding.UTF8.GetBytes("{\"ok\":true}");
                    bool badAction = false;
                    lock (state.Gate)
                    {
                        RadarDemoSim sim = state.Sim;
                        if (qs.TryGetValue("mode", out string? requestedMode) && !string.IsNullOrWhiteSpace(requestedMode))
                        {
                            string normalized = RadarPresets.Normalize(requestedMode);
                            if (!string.Equals(normalized, sim.Mode, StringComparison.Ordinal))
                            {
                                sim = new RadarDemoSim(normalized);
                                state.Sim = sim;
                            }
                        }

                        if (qs.TryGetValue("action", out string? action))
                        {
                            switch (action)
                            {
                                case "play":
                                    sim.Playing = true;
                                    break;
                                case "pause":
                                    sim.Playing = false;
                                    break;
                                case "toggle":
                                    sim.Playing = !sim.Playing;
                                    break;
                                case "step":
                                    sim.Playing = false;
                                    sim.StepFrame();
                                    break;
                                case "reset":
                                    sim.Reset();
                                    break;
                                default:
                                    badAction = true;
                                    break;
                            }
                        }
                    }

                    if (badAction)
                    {
                        await WriteResponseAsync(stream, "400 Bad Request", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Unknown action\"}"));
                        return;
                    }

                    await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", ok);
                    return;
                }

                await WriteResponseAsync(stream, "404 Not Found", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Not found\"}"));
            }
            catch (ArgumentException ex)
            {
                await TryWriteErrorAsync(client, "400 Bad Request", ex.Message);
            }
            catch (IOException)
            {
                // Browser disconnected or the request stream timed out.
            }
            catch (ObjectDisposedException)
            {
                // Browser disconnected while a response was in flight.
            }
            catch (Exception ex)
            {
                await TryWriteErrorAsync(client, "500 Internal Server Error", ex.Message);
            }
        }
    }

    private static async Task TryWriteErrorAsync(TcpClient client, string status, string message)
    {
        try
        {
            using NetworkStream stream = client.GetStream();
            string payload = JsonSerializer.Serialize(new { error = message }, JsonOptions);
            await WriteResponseAsync(stream, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(payload));
        }
        catch
        {
            // Connection already gone.
        }
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string status, string contentType, byte[] body)
    {
        string head =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headerBytes);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body);
        }

        await stream.FlushAsync();
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=');
            if (equals < 0)
            {
                result[Uri.UnescapeDataString(pair)] = string.Empty;
            }
            else
            {
                result[Uri.UnescapeDataString(pair[..equals])] = Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
        }

        return result;
    }

    private static int RunSmoke()
    {
        bool passed = true;
        foreach (string mode in new[] { RadarPresets.AesaId, RadarPresets.MechanicalId })
        {
            var sim = new RadarDemoSim(mode);
            SimDiagnostics initial = sim.GetDiagnostics();
            RadarFrameDto initialFrame = sim.BuildFrame();
            Console.WriteLine($"[{mode}] warmup {sim.GetTimeSeconds():F2}s: beams={initial.TotalBeams} raw={initial.TotalRawReturns} accepted={initial.TotalAcceptedReturns} rejected={initial.TotalRejectedReturns} active={initial.CurrentActiveTracks} firm={initial.CurrentFirmTracks} tentative={initial.CurrentTentativeTracks} coasting={initial.CurrentCoastingTracks}");
            Console.WriteLine($"[{mode}] warmup history: beams={initialFrame.Stats.Beams} search={initialFrame.Stats.SearchBeams} track={initialFrame.Stats.TrackBeams} returns={initialFrame.Stats.AcceptedReturns} tracks={initialFrame.Tracks.Length}");

            for (int i = 0; i < 240; i++)
            {
                sim.StepFrame();
            }

            SimDiagnostics end = sim.GetDiagnostics();
            RadarFrameDto frame = sim.BuildFrame();
            string json = JsonSerializer.Serialize(frame, JsonOptions);
            using JsonDocument parsed = JsonDocument.Parse(json);
            bool jsonOk = parsed.RootElement.GetProperty("schemaVersion").GetInt32() == 1 &&
                          parsed.RootElement.GetProperty("mode").GetString() == mode &&
                          parsed.RootElement.TryGetProperty("beams", out _) &&
                          parsed.RootElement.TryGetProperty("returns", out _) &&
                          parsed.RootElement.TryGetProperty("tracks", out _);

            Console.WriteLine($"[{mode}] +8s {sim.GetTimeSeconds():F2}s: beams={end.TotalBeams} raw={end.TotalRawReturns} mainlobeRaw={end.RawMainlobeReturns} accepted={end.TotalAcceptedReturns} rejected={end.TotalRejectedReturns} beamsWithReturns={end.BeamsWithReturns} multiReturnBeams={end.BeamsWithMultipleReturns} maxReturnsInBeam={end.MaxReturnsInBeam} active={end.CurrentActiveTracks} firm={end.CurrentFirmTracks} tentative={end.CurrentTentativeTracks} coasting={end.CurrentCoastingTracks} peaks(active={end.PeakActiveTracks}, firm={end.PeakFirmTracks}, tentative={end.PeakTentativeTracks}, coasting={end.PeakCoastingTracks})");
            Console.WriteLine($"[{mode}] frame: {Encoding.UTF8.GetByteCount(json)} bytes, history beams={frame.Stats.Beams} search={frame.Stats.SearchBeams} track={frame.Stats.TrackBeams} returns={frame.Stats.AcceptedReturns} tracks={frame.Tracks.Length}");
            Console.WriteLine($"[{mode}] tracks: {string.Join(", ", frame.Tracks.Select(t => $"#{t.TrackId}:{t.State}:T{t.TargetHint}@{t.RangeM / 1000.0:F1}km[v{t.SpeedMps:F0},d{t.LastDetectionAgeS:F2}]"))}");

            var reference = new RadarDemoSim(mode);
            for (int i = 0; i < 240; i++)
            {
                reference.StepFrame();
                _ = reference.BuildFrame();
            }

            bool observerOk = JsonSerializer.Serialize(reference.BuildFrame(), JsonOptions) == json &&
                frame.Tracks.All(t =>
                {
                    var f = t.Filter;
                    return f.VarEast > 0 && f.VarNorth > 0 && f.VarEast * f.VarNorth >= f.CovEN * f.CovEN &&
                        (mode == RadarPresets.AesaId
                            ? f.Models is { } m && Math.Abs(m.Cv + m.Ca - 1) < 1e-8 &&
                              Math.Abs(m.Cv * m.CvEast + m.Ca * m.CaEast - f.East) < 1e-6 &&
                              Math.Abs(m.Cv * m.CvNorth + m.Ca * m.CaNorth - f.North) < 1e-6
                            : f.Models is null);
                });
            Console.WriteLine($"[{mode}] filter snapshots and frame replay {observerOk}");
            bool modeOk = jsonOk && observerOk &&
                          end.TotalBeams > 0 &&
                          end.TotalRawReturns > 0 &&
                          end.TotalAcceptedReturns > 0 &&
                          end.PeakFirmTracks >= 4 &&
                          frame.Stats.Beams > 0 &&
                          frame.Tracks.Length > 0;
            if (mode == RadarPresets.AesaId)
            {
                modeOk &= initialFrame.Stats.SearchBeams > 0 && initialFrame.Stats.TrackBeams > 0;
            }

            Console.WriteLine($"[{mode}] {(modeOk ? "PASS" : "FAIL")}");
            passed &= modeOk;
        }

        var first = new RadarDemoSim(RadarPresets.AesaId);
        for (int i = 0; i < 60; i++)
        {
            first.StepFrame();
        }

        string fingerprintA = first.GetDeterminismFingerprint();
        first.Reset();
        for (int i = 0; i < 60; i++)
        {
            first.StepFrame();
        }

        string fingerprintB = first.GetDeterminismFingerprint();
        bool deterministic = fingerprintA == fingerprintB;
        Console.WriteLine($"[determinism] reset-and-replay {(deterministic ? "PASS" : "FAIL")}: {fingerprintA}");
        passed &= deterministic;

        Console.WriteLine(passed ? "SMOKE PASS" : "SMOKE FAIL");
        return passed ? 0 : 1;
    }
}

internal sealed class RadarServerState
{
    public object Gate { get; } = new();
    public RadarDemoSim Sim { get; set; } = new();
}
