using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AerthelGenealogia
{
    static class Program
    {
        private static string BaseDir;
        private static string UiPath;
        private static string DbPath;
        private static TcpListener Listener;
        private static int Port;
        private static bool Running = true;

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(exeDir, "ui.html")))
            {
                BaseDir = exeDir;
            }
            else if (File.Exists(Path.Combine(exeDir, "Arvore_Genealogica_Aerthel", "ui.html")))
            {
                BaseDir = Path.Combine(exeDir, "Arvore_Genealogica_Aerthel");
            }
            else
            {
                BaseDir = exeDir;
            }

            UiPath = Path.Combine(BaseDir, "ui.html");
            DbPath = Path.Combine(BaseDir, "aerthel_genealogia_db.json");

            if (!File.Exists(DbPath))
            {
                File.WriteAllText(DbPath, "{\n  \"meta\": { \"currentYear\": 590 },\n  \"houses\": [],\n  \"beliefs\": [],\n  \"characters\": [],\n  \"unions\": []\n}\n", Encoding.UTF8);
            }

            // Start local TCP HTTP server on available port
            Listener = new TcpListener(IPAddress.Loopback, 0);
            Listener.Start();
            Port = ((IPEndPoint)Listener.LocalEndpoint).Port;

            Thread serverThread = new Thread(ServerLoop);
            serverThread.IsBackground = true;
            serverThread.Start();

            string url = "http://127.0.0.1:" + Port + "/";
            LaunchAppWindow(url);

            // Keep server alive until user closes or via tray/hidden message loop with auto-shutdown after 12h
            // Even better: show a small compact control status window so the user can see the database path, open the window again, or close the server cleanly!
            Form controller = new Form();
            controller.Text = "Aerthel — Servidor Local de Genealogia";
            controller.Width = 420;
            controller.Height = 175;
            controller.StartPosition = FormStartPosition.CenterScreen;
            controller.BackColor = System.Drawing.Color.FromArgb(14, 19, 26);
            controller.ForeColor = System.Drawing.Color.FromArgb(226, 232, 240);
            controller.FormBorderStyle = FormBorderStyle.FixedDialog;
            controller.MaximizeBox = false;

            Label lbl = new Label();
            lbl.Text = "⚜️ Aerthel — Estúdio de Árvore Genealógica ativo\nBanco salvo em: aerthel_genealogia_db.json\n(Mantenha esta pequena janela aberta ou minimizada enquanto usa o app)";
            lbl.AutoSize = false;
            lbl.Left = 16;
            lbl.Top = 14;
            lbl.Width = 380;
            lbl.Height = 60;
            controller.Controls.Add(lbl);

            Button btnOpen = new Button();
            btnOpen.Text = "Abrir Janela da Árvore";
            btnOpen.Left = 16;
            btnOpen.Top = 84;
            btnOpen.Width = 180;
            btnOpen.Height = 34;
            btnOpen.BackColor = System.Drawing.Color.FromArgb(212, 175, 55);
            btnOpen.ForeColor = System.Drawing.Color.Black;
            btnOpen.FlatStyle = FlatStyle.Flat;
            btnOpen.Click += (s, e) => LaunchAppWindow(url);
            controller.Controls.Add(btnOpen);

            Button btnFolder = new Button();
            btnFolder.Text = "Abrir Pasta do Banco";
            btnFolder.Left = 208;
            btnFolder.Top = 84;
            btnFolder.Width = 175;
            btnFolder.Height = 34;
            btnFolder.BackColor = System.Drawing.Color.FromArgb(30, 41, 59);
            btnFolder.ForeColor = System.Drawing.Color.White;
            btnFolder.FlatStyle = FlatStyle.Flat;
            btnFolder.Click += (s, e) => Process.Start("explorer.exe", BaseDir);
            controller.Controls.Add(btnFolder);

            controller.FormClosing += (s, e) =>
            {
                Running = false;
                try { Listener.Stop(); } catch { }
            };

            Application.Run(controller);
        }

        private static void LaunchAppWindow(string url)
        {
            string[] browserPaths = new string[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
            };

            foreach (string bp in browserPaths)
            {
                if (File.Exists(bp))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = bp,
                            Arguments = "--app=" + url + " --window-size=1440,900",
                            UseShellExecute = true
                        });
                        return;
                    }
                    catch { }
                }
            }

            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch { }
        }

        private static void ServerLoop()
        {
            while (Running)
            {
                try
                {
                    TcpClient client = Listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch
                {
                    if (!Running) break;
                }
            }
        }

        private static void HandleClient(object obj)
        {
            using (TcpClient client = (TcpClient)obj)
            using (NetworkStream stream = client.GetStream())
            {
                try
                {
                    stream.ReadTimeout = 5000;
                    // Read HTTP headers
                    MemoryStream headerMs = new MemoryStream();
                    int b;
                    int state = 0;
                    while ((b = stream.ReadByte()) != -1)
                    {
                        headerMs.WriteByte((byte)b);
                        if (b == '\r' && (state == 0 || state == 2)) state++;
                        else if (b == '\n' && (state == 1 || state == 3)) state++;
                        else state = 0;
                        if (state == 4) break;
                    }

                    string headerStr = Encoding.ASCII.GetString(headerMs.ToArray());
                    if (string.IsNullOrEmpty(headerStr)) return;

                    string[] lines = headerStr.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                    string[] reqParts = lines[0].Split(' ');
                    if (reqParts.Length < 2) return;
                    string method = reqParts[0].ToUpperInvariant();
                    string path = reqParts[1].Split('?')[0];

                    int contentLength = 0;
                    foreach (string line in lines)
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(line.Substring(15).Trim(), out contentLength);
                        }
                    }

                    byte[] bodyBytes = new byte[contentLength];
                    int readTotal = 0;
                    while (readTotal < contentLength)
                    {
                        int r = stream.Read(bodyBytes, readTotal, contentLength - readTotal);
                        if (r <= 0) break;
                        readTotal += r;
                    }

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                    {
                        byte[] htmlBytes = File.Exists(UiPath)
                            ? File.ReadAllBytes(UiPath)
                            : Encoding.UTF8.GetBytes("<h1>Arquivo ui.html nao encontrado</h1>");
                        SendResponse(stream, "200 OK", "text/html; charset=utf-8", htmlBytes);
                    }
                    else if (method == "GET" && path == "/api/db")
                    {
                        byte[] dbBytes = File.Exists(DbPath)
                            ? File.ReadAllBytes(DbPath)
                            : Encoding.UTF8.GetBytes("{\"meta\":{\"currentYear\":590},\"houses\":[],\"beliefs\":[],\"characters\":[],\"unions\":[]}");
                        SendResponse(stream, "200 OK", "application/json; charset=utf-8", dbBytes);
                    }
                    else if (method == "POST" && path == "/api/db")
                    {
                        string jsonBody = Encoding.UTF8.GetString(bodyBytes, 0, readTotal);
                        if (!string.IsNullOrWhiteSpace(jsonBody))
                        {
                            File.WriteAllText(DbPath, jsonBody, Encoding.UTF8);
                        }
                        byte[] okBytes = Encoding.UTF8.GetBytes("{\"ok\":true}");
                        SendResponse(stream, "200 OK", "application/json; charset=utf-8", okBytes);
                    }
                    else
                    {
                        byte[] notFound = Encoding.UTF8.GetBytes("Not Found");
                        SendResponse(stream, "404 Not Found", "text/plain; charset=utf-8", notFound);
                    }
                }
                catch { }
            }
        }

        private static void SendResponse(NetworkStream stream, string status, string contentType, byte[] body)
        {
            string header = "HTTP/1.1 " + status + "\r\n" +
                            "Content-Type: " + contentType + "\r\n" +
                            "Content-Length: " + body.Length + "\r\n" +
                            "Cache-Control: no-cache\r\n" +
                            "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }
    }
}
