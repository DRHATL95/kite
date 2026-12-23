namespace Kite.Engine;

/// <summary>The stream calls of <see cref="KiteEngine"/>; a seam so the app's stream view model can be tested with a fake.</summary>
public interface IStreamEngine
{
    void Connect(string serverId, StreamOptions o);
    void Disconnect();
    void SetVolume(float v);
    void SetVideoEnabled(bool on, bool keepClipping = false);
    void SaveClip(string dir);
    void SetControllerMapping(string? json);
    bool Key(string w3cCode, bool down);
    void ReleaseKeys();
}
