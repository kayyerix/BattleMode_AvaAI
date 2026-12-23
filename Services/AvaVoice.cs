using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace BattleMode.Services;

public enum VoiceResult { Done, Cancelled, Failed }

/// <summary>Suara Ava: satu proses Python yang selalu siap, audio diputar sambil diunduh.</summary>
public static class AvaVoice
{
    // Protokol: stdin = satu baris JSON; stdout = [int32 panjang][mp3]..., 0 = selesai, -1 = gagal.
    private const string Script = """
import sys, json, asyncio, struct, edge_tts
out = sys.stdout.buffer
def send(b):
    out.write(struct.pack('<i', len(b)) + b); out.flush()
async def say(t):
    async for c in edge_tts.Communicate(t, 'en-US-AvaNeural', rate='-10%', pitch='-2Hz').stream():
        if c['type'] == 'audio' and c['data']: send(c['data'])
while True:
    line = sys.stdin.buffer.readline()
    if not line: break
    try:
        asyncio.run(asyncio.wait_for(say(json.loads(line)['text']), 120)); send(b'')
    except Exception:
        out.write(struct.pack('<i', -1)); out.flush()
""";

    private static readonly object Lock = new();
    private static Process? _helper;
    private static WaveOutEvent? _output;
    private static int _generation;
    private static bool _busy, _quit;

    /// <summary>Cadangan tanpa internet: Zira, atau suara perempuan lain yang terpasang.</summary>
    public static void UseFemale(System.Speech.Synthesis.SpeechSynthesizer voice)
    {
        foreach (var v in voice.GetInstalledVoices())
            if (v.Enabled && v.VoiceInfo.Name.Contains("Zira")) { voice.SelectVoice(v.VoiceInfo.Name); return; }
        voice.SelectVoiceByHints(System.Speech.Synthesis.VoiceGender.Female);
    }

    /// <summary>Nyalakan Python lebih dulu (tanpa memakai internet).</summary>
    public static void Warm()
    {
        lock (Lock)
        {
            try { Helper(); }
            catch (Exception ex) { Logger.Warn("Voice helper failed: " + ex.GetType().Name); }
        }
    }

    private static Process Helper()
    {
        if (_helper is { HasExited: false }) return _helper;
        var info = new ProcessStartInfo("py") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in new[] { "-u", "-c", Script }) info.ArgumentList.Add(a);
        return _helper = Process.Start(info)!;
    }

    private static void Kill()
    {
        try { _helper?.Kill(true); }
        catch (Exception ex) { Logger.Warn("Voice helper not stopped: " + ex.GetType().Name); }
        _helper = null;
    }

    public static void Stop()
    {
        lock (Lock)
        {
            _generation++;
            _output?.Stop();
            if (!_busy) return;
            Kill(); // unduhan yang dibatalkan tidak diteruskan (hemat kuota)
            _busy = false;
        }
        if (!_quit) Task.Run(Warm);
    }

    public static void Shutdown()
    {
        _quit = true;
        lock (Lock) { _generation++; _output?.Stop(); Kill(); }
    }

    public static async Task<VoiceResult> SpeakAsync(string text)
    {
        Stop();
        int id = Volatile.Read(ref _generation);
        var result = await Task.Run(() => Play(text, id));
        // Tanpa internet tetap suara Ava: pakai rekaman kalimat offline.
        if (result == VoiceResult.Failed && text != Lines.Offline && File.Exists(Cached(Lines.Offline))
            && id == Volatile.Read(ref _generation))
            return await Task.Run(() => Play(Lines.Offline, id));
        return result;
    }

    private static string Cached(string text) => Path.Combine(ConfigurationService.DataDirectory, "voice",
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text))) + ".mp3");

    private const string SaveScript = """
import sys, json, os, asyncio, edge_tts
async def main():
    for text, path in json.loads(sys.stdin.buffer.readline()):
        await edge_tts.Communicate(text, 'en-US-AvaNeural', rate='-10%', pitch='-2Hz').save(path + '.tmp')
        os.replace(path + '.tmp', path)
asyncio.run(main())
""";

    /// <summary>Rekam kalimat yang belum tersimpan (hanya sekali per kalimat, hemat kuota).</summary>
    public static void Prefetch(params string[] lines)
    {
        try
        {
            var missing = lines.Where(t => !File.Exists(Cached(t))).Select(t => new[] { t, Cached(t) }).ToArray();
            if (missing.Length == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(missing[0][1])!);
            var info = new ProcessStartInfo("py") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true };
            info.ArgumentList.Add("-c"); info.ArgumentList.Add(SaveScript);
            using var process = Process.Start(info)!;
            process.StandardInput.BaseStream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(missing) + "\n"));
            process.StandardInput.Close();
        }
        catch (Exception ex) { Logger.Warn("Voice prefetch failed: " + ex.GetType().Name); }
    }

    private static VoiceResult Play(string text, int id)
    {
        var clock = Stopwatch.StartNew();
        bool started = false;
        WaveOutEvent? output = null;
        IMp3FrameDecompressor? decoder = null;
        Timer? watchdog = null;
        try
        {
            Stream stream;
            Process? helper = null;
            if (File.Exists(Cached(text))) stream = File.OpenRead(Cached(text));
            else
            {
                lock (Lock)
                {
                    if (id != _generation) return VoiceResult.Cancelled;
                    helper = Helper();
                    _busy = true;
                    var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { text }) + "\n");
                    helper.StandardInput.BaseStream.Write(line);
                    helper.StandardInput.BaseStream.Flush();
                }
                var process = helper;
                watchdog = new Timer(_ => { try { process.Kill(true); } catch (Exception ex) { Logger.Warn("Voice timeout: " + ex.GetType().Name); } }, null, 15000, Timeout.Infinite);
                stream = new Chunks(process.StandardOutput.BaseStream, () => watchdog.Change(15000, Timeout.Infinite));
            }
            using var source = stream;
            BufferedWaveProvider? buffer = null;
            var pcm = new byte[65536];
            var done = new ManualResetEventSlim();
            while (id == Volatile.Read(ref _generation))
            {
                Mp3Frame? frame;
                try { frame = Mp3Frame.LoadFromStream(stream); }
                catch (EndOfStreamException) { frame = null; }
                if (frame == null) break;
                if (decoder == null)
                {
                    decoder = new AcmMp3FrameDecompressor(new Mp3WaveFormat(frame.SampleRate,
                        frame.ChannelMode == ChannelMode.Mono ? 1 : 2, frame.FrameLength, frame.BitRate));
                    buffer = new BufferedWaveProvider(decoder.OutputFormat) { BufferDuration = TimeSpan.FromSeconds(300), DiscardOnBufferOverflow = true };
                }
                int n = decoder.DecompressFrame(frame, pcm, 0);
                buffer!.AddSamples(pcm, 0, n);
                if (!started && buffer.BufferedDuration.TotalMilliseconds >= 250) Start();
            }
            watchdog?.Dispose();
            lock (Lock) { if (id != _generation) return VoiceResult.Cancelled; _busy = false; }
            if (buffer == null) return VoiceResult.Failed;
            if (!started) Start();
            buffer.ReadFully = false; // berhenti sendiri setelah sisa audio habis
            done.Wait(TimeSpan.FromSeconds(310));
            return id == Volatile.Read(ref _generation) ? VoiceResult.Done : VoiceResult.Cancelled;

            void Start()
            {
                lock (Lock)
                {
                    if (id != _generation) return;
                    output = new WaveOutEvent();
                    output.PlaybackStopped += (_, _) => done.Set();
                    output.Init(buffer);
                    output.Play();
                    _output = output;
                    started = true;
                }
                Logger.Info($"Voice timing: speech starts after {clock.ElapsedMilliseconds} ms");
            }
        }
        catch (Exception ex)
        {
            if (id != Volatile.Read(ref _generation)) return VoiceResult.Cancelled;
            Logger.Warn("Ava voice failed: " + ex.GetType().Name);
            lock (Lock) { Kill(); _busy = false; }
            return started ? VoiceResult.Done : VoiceResult.Failed;
        }
        finally
        {
            watchdog?.Dispose();
            lock (Lock) { if (ReferenceEquals(_output, output)) _output = null; }
            output?.Dispose();
            decoder?.Dispose();
        }
    }

    /// <summary>Menggabungkan potongan dari helper jadi satu aliran MP3.</summary>
    private sealed class Chunks : Stream
    {
        private readonly BinaryReader _in;
        private readonly Action _alive;
        private byte[] _chunk = Array.Empty<byte>();
        private int _at;
        private bool _end;
        private long _position;
        public bool Complete { get; private set; }

        public Chunks(Stream source, Action alive) { _in = new BinaryReader(source, Encoding.UTF8, true); _alive = alive; }

        public override int Read(byte[] target, int offset, int count)
        {
            int total = 0;
            while (total < count && !_end)
            {
                if (_at == _chunk.Length)
                {
                    int size = _in.ReadInt32(); // EndOfStreamException kalau Python mati
                    if (size <= 0) { _end = true; Complete = size == 0; break; }
                    _chunk = _in.ReadBytes(size); _at = 0; _alive();
                }
                int n = Math.Min(count - total, _chunk.Length - _at);
                Buffer.BlockCopy(_chunk, _at, target, offset + total, n);
                _at += n; total += n;
            }
            _position += total;
            return total;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
