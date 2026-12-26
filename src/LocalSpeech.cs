// Desktop .NET Framework helper. Reads one bounded WAV from stdin, no files or network.
using System;
using System.IO;
using System.Speech.Recognition;
using System.Text;
using System.Globalization;
using System.Linq;

class LocalSpeech
{
    static int Main()
    {
        try
        {
            using (var audio = new MemoryStream())
            {
                var input = Console.OpenStandardInput();
                var buffer = new byte[8192];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    audio.Write(buffer, 0, n);
                    if (audio.Length > 480044) return 2;
                }
                audio.Position = 0;
                var installed = SpeechRecognitionEngine.InstalledRecognizers();

                var language = installed.FirstOrDefault(r => r.Culture.Name == CultureInfo.CurrentUICulture.Name)
                    ?? installed.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "zh") ?? installed.FirstOrDefault();
                using (var engine = language == null ? new SpeechRecognitionEngine() : new SpeechRecognitionEngine(language))
                {
                    engine.LoadGrammar(new DictationGrammar());
                    engine.SetInputToWaveStream(audio);
                    var result = new StringBuilder();
                    for (int i=0; i<12; i++)
                    {
                        var line = engine.Recognize();
                        if (line == null) break;
                        result.Append(line.Text).Append(" ");
                    }
                    var bytes = Encoding.UTF8.GetBytes(result.ToString().Trim());
                    Console.OpenStandardOutput().Write(bytes, 0, bytes.Length);
                }
            }
            return 0;
        }
        catch (PlatformNotSupportedException) { return 3; }
        catch { return 1; }
    }
}


