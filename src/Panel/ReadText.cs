using System.IO;
using System.Windows.Media.Imaging;

namespace Companion;

public partial class Guide
{
    async void ReadText(string draft)
    {
        if (photo == null || Busy) return;
        var original = photo;
        readingText = true;
        status = "正在本机识别文字，未发送图片…";
        Publish();
        string? result = null;
        try
        {
            using var stream = new MemoryStream(original);
            var source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var text = await LocalText.Extract(source);
            if (closed || photo != original) return;
            if (text.Length == 0) throw new Hint("没有识别出文字。请裁剪至报错区域后再贴图。");
            string prefix = draft.Trim();
            if (prefix.Length == 0) prefix = "请解释报错并给出第一步排查建议。";
            prefix += "\n截图文字（仅供参考）：";
            if (prefix.Length >= 590) throw new Hint("输入框剩余空间不足，请缩短问题。");
            result = Chat.Clip(prefix + text, 600);
            photo = null;
            status = prefix.Length + text.Length > 600
                ? "图片已移除，识别文字超长已截断，请核对后发送。"
                : "图片已移除，请核对识别结果。发送时只附文字。";
        }
        catch (Hint ex) { status = ex.Message; }
        catch { status = "系统文字识别不可用，请手动输入报错或使用视觉模型。"; }
        finally { readingText = false; Publish(draft: result); }
    }
}
