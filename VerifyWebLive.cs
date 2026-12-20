using System;
using System.Text;
using System.Threading;
using TramMa;

static class VerifyWebLive
{
    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            using (var web = new WebLookup())
            using (var time = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                var official = web.Find("tổng thống hoa kỳ là ai", time.Token).GetAwaiter().GetResult();
                if (official.ConfirmedAnswer == null || official.Sources.Count != 1 ||
                    official.Sources[0].Link.Host != "www.whitehouse.gov")
                    throw new InvalidOperationException("Current president was not confirmed by the White House page.");
                Console.WriteLine(official.ConfirmedAnswer);
                Console.WriteLine(official.Sources[0].Link);
                var general = web.Find("Ollama official documentation", time.Token).GetAwaiter().GetResult();
                if (general.Sources.Count == 0) throw new InvalidOperationException("No general web results.");
                Console.WriteLine("General web search sources: " + general.Sources.Count);
                Console.WriteLine(general.Sources[0].Title);
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
