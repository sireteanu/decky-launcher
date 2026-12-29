using System; using System.Net; using System.Text; using System.Threading;
class F { static void Main() {
  Console.WriteLine("fake decky " + V.N + " cwd=" + Environment.CurrentDirectory + " tmp=" + Environment.GetEnvironmentVariable("TMP"));
#if BAD
  Environment.Exit(1);
#elif HANG
  Thread.Sleep(-1);
#else
  HttpListener l = new HttpListener(); l.Prefixes.Add("http://127.0.0.1:1337/"); l.Start();
  while (true) { var c = l.GetContext(); string p = c.Request.Url.AbsolutePath; byte[] b = Encoding.ASCII.GetBytes(V.N);
    c.Response.OutputStream.Write(b,0,b.Length); c.Response.Close();
    if (p.StartsWith("/exit/")) { Thread.Sleep(100); Environment.Exit(int.Parse(p.Substring(6))); } }
#endif
} }
