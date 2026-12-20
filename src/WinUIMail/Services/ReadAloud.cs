using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace WinUIMail.Services;

/// <summary>
/// "Read aloud" for the open message: Windows' own text-to-speech voice (the one picked in Windows Settings >
/// Time &amp; language > Speech), played through the default speakers. Nothing leaves the PC.
/// </summary>
public sealed class ReadAloud : IDisposable
{
    private readonly SpeechSynthesizer _synth = new();
    private readonly MediaPlayer _player = new();
    private int _version;

    public ReadAloud()
    {
        _player.MediaEnded += (_, _) => SetSpeaking(false);
        _player.MediaFailed += (_, _) => SetSpeaking(false);
    }

    /// <summary>Raised (on a background thread) when reading starts or stops.</summary>
    public event EventHandler? SpeakingChanged;

    public bool IsSpeaking { get; private set; }

    /// <summary>Starts reading the text, stopping anything read before.</summary>
    public async Task SpeakAsync(string text)
    {
        Stop();
        var version = ++_version;
        SetSpeaking(true);
        try
        {
            var stream = await _synth.SynthesizeTextToStreamAsync(text);
            if (version != _version)
            {
                stream.Dispose();
                return;
            }

            _player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            _player.Play();
        }
        catch
        {
            if (version == _version) SetSpeaking(false);
            throw;
        }
    }

    public void Stop()
    {
        _version++;
        _player.Pause();
        _player.Source = null;
        SetSpeaking(false);
    }

    private void SetSpeaking(bool speaking)
    {
        if (IsSpeaking == speaking) return;
        IsSpeaking = speaking;
        SpeakingChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _player.Dispose();
        _synth.Dispose();
    }
}
