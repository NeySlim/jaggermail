namespace Wino.Mail.ViewModels.Voice;

/// <summary>
/// The one switch for every dictation surface of Wino Assistant: the microphone button, the voice shortcut, the
/// microphone settings and the voice entries of the shortcut lists. Requests are typed only until a transcriber runs on
/// this device; that step turns this on, and its text enters through the same door as typed text. No audio ever leaves
/// the device.
/// </summary>
public static class AssistantDictation
{
    public static bool IsAvailable => false;
}
