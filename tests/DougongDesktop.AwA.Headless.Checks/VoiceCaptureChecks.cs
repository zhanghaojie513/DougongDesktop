using System.Buffers.Binary;
using DougongDesktop.App.Platform;
using SDL3;

internal static class VoiceCaptureChecks
{
    private const string Driver = "SDL_AUDIO_DRIVER";

    public static void Run()
    {
        void Require(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
        void SetDriver(string name) => Require(SDL.SetHintWithPriority(Driver, name, SDL.HintPriority.Override)
            && SDL.GetHint(Driver) == name, "Failed to isolate SDL audio driver");
        void Released() => Require(SDL.WasInit(SDL.InitFlags.Audio) == 0, "Audio subsystem still active");

        Released();
        var prior = SDL.GetHint(Driver);
        try
        {
            // Never request access to a physical microphone, including on macOS developer machines.
            SetDriver("dummy");
            using IVoiceRecorder recorder = OperatingSystem.IsMacOS() ? new SdlVoiceRecorder() : new VoiceAudioRecorder();
            using var received = new ManualResetEventSlim();
            string? failure = null;
            recorder.ErrorOccurred += message => failure = message;
            recorder.LevelUpdated += (rms, ms) => { if (rms == 0 && ms > 0) received.Set(); };
            void Start()
            {
                var error = recorder.StartAsync().GetAwaiter().GetResult();
                Require(error == null && SDL.GetCurrentAudioDriver() == "dummy", error ?? "Wrong driver");
            }
            Start();
            Require(recorder.StartAsync().Result != null, "Recording started twice");
            Require(received.Wait(TimeSpan.FromSeconds(4)), failure ?? "No native recording frames");
            var (bytes, error) = recorder.StopAndReadWavAsync().Result;
            Released();
            Require(bytes is { Length: > 44 } && bytes.Length % 2 == 0, error ?? "Empty WAV");
            var wav = bytes!.AsSpan();
            Require(wav.StartsWith("RIFF"u8) && wav[8..].StartsWith("WAVEfmt "u8) && wav[36..].StartsWith("data"u8) &&
                BinaryPrimitives.ReadInt32LittleEndian(wav[4..]) == wav.Length - 8 &&
                BinaryPrimitives.ReadInt32LittleEndian(wav[40..]) == wav.Length - 44 &&
                BinaryPrimitives.ReadInt16LittleEndian(wav[20..]) == 1 &&
                BinaryPrimitives.ReadInt16LittleEndian(wav[22..]) == 1 &&
                BinaryPrimitives.ReadInt32LittleEndian(wav[24..]) == 16000 &&
                BinaryPrimitives.ReadInt16LittleEndian(wav[34..]) == 16, "Invalid PCM WAV");
            for (int i = 0; i < 3; i++)
            {
                Start();
                recorder.Cancel();
                recorder.Cancel();
                Released();
                Require(recorder.StopAndReadWavAsync().Result.WavBytes == null, "Cancelled recording retained audio");
            }
            SetDriver("dougong-missing-driver");
            Require(recorder.StartAsync().Result != null, "Unavailable audio driver reported success");
            Released();
            SetDriver("dummy");
            Start();
            recorder.Dispose();
            Released();
            Require(recorder.StartAsync().Result != null && failure == null, failure ?? "Disposed recorder restarted");
            Console.WriteLine("VOICE CAPTURE PASS · " + System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier);
        }
        finally
        {
            if (string.IsNullOrEmpty(prior)) SDL.ResetHint(Driver);
            else SetDriver(prior);
        }
    }
}
