namespace MegaModern.App;

internal static class UserText
{
    // Keep diagnostic messages in the download engine; shorten only their display.
    public static string Compact(string message) => message switch
    {
        "缺少视频预览组件，请使用包含 media/ffmpeg.exe 的完整便携包。" => "缺少预览组件，请重新解压完整安装包。",
        "未能读取视频时长或索引。此文件可能不支持少量片段预览，可以直接下载。" => "此视频暂不支持预览，可直接下载。",
        "此文件没有可解码的视频画面，或视频格式不受支持。" => "无法预览此视频格式。",
        "此位置未能解码，可能缺少可用关键帧。" => "此位置无法生成截图。",
        "视频索引或片段读取超时，请检查网络后重试，或直接下载文件。" => "预览超时，请重试或直接下载。",
        "自动分块修复仍未通过完整性校验，已保留修复前的数据与下载进度。请检查网络后重试；不会自动清空整文件。" => "修复未成功，进度已保留。请检查网络后重试。",
        "服务器返回的分块长度不正确，已停止以保护文件。" or
        "服务器返回的分块偏移不正确。" => "下载数据异常，请重试。",
        "预览分块长度不正确，已停止读取。" or
        "预览分块偏移不正确，已停止读取。" => "预览数据异常，请重新生成。",
        _ => message
    };
}
