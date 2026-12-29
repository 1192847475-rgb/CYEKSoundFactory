using System.Text.Json;
using System.Windows;

namespace CYEKSoundFactory;

public static class CyekWaveDrop
{
    public const string Format = "CYEK.Factory.Wave.v1";

    // Keep CF_HDROP first. Only exported audio is described, never source-library paths.
    public static DataObject Create(string path, Clip clip, int startFrame = 0, bool rack = false)
    {
        var data = new DataObject(DataFormats.FileDrop, new[] { path });
        if (clip.Channels is not (1 or 2) || clip.Rate <= 0 || clip.Frames <= 0)
            return data;
        var descriptor = JsonSerializer.SerializeToUtf8Bytes(new
        {
            protocol = "CYEK-WAVE", protocol_version = "1.1", app_version = Updates.Tag,
            file_name = Path.GetFileName(path), sample_rate = clip.Rate,
            channels = clip.Channels, frames = clip.Frames,
            render_stage = rack ? "rack" : "preview",
            selection_start_frame = startFrame, selection_end_frame = (long)startFrame + clip.Frames
        });
        data.SetData(Format, new MemoryStream(descriptor, writable: false), false);
        return data;
    }
}
