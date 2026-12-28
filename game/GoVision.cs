using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeepDive.Play
{
    // Mirrors the existing DeepDive overlay's OpenCode Go provider, with a
    // separate conversation id. Never take an endpoint from the model or UI.
    internal sealed class GoVision
    {
        public const string Model="deepseek-v4.1-flash";
        const string Endpoint="https://opencode.ai/inference/go/openai/v1/chat/completions";
        readonly string sessionId="deepdive-game-"+Guid.NewGuid().ToString("N");
        static string FindKey()
        {
            string home=Environment.GetEnvironmentVariable("DSH_HOME");
            if(String.IsNullOrWhiteSpace(home))
                home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".dsh");
            const string name="OPENCODE_GO_API_KEY:";
            foreach(string f in new string[]{".credentials.yaml","credentials.yaml"})
            {
                string path=Path.Combine(home,f);
                if(!File.Exists(path)) continue;
                foreach(string source in File.ReadLines(path,Encoding.UTF8))
                {
                    string line=source.TrimStart();
                    if(!line.StartsWith(name,StringComparison.Ordinal)) continue;
                    string s=line.Substring(name.Length).Trim();
                    int comment=s.IndexOf(" #",StringComparison.Ordinal);
                    if(comment>=0) s=s.Substring(0,comment).Trim();
                    if(s.Length>1 && (s[0]=='"' || s[0]=='\'') && s[s.Length-1]==s[0]) s=s.Substring(1,s.Length-2);
                    if(s.Length>=8 && s.Length<1024 && !s.Contains(" ")) return s;
                }
            }
            return null;
        }
        internal static bool Configured {get { try {return !String.IsNullOrWhiteSpace(FindKey());} catch{return false;} }}
        public static Bitmap Resize(Bitmap src, int limit)
        {
            double ratio=Math.Min(1.0, Math.Min((double)limit/src.Width, (double)limit/src.Height));
            var dst=new Bitmap((int)Math.Round(src.Width*ratio),(int)Math.Round(src.Height*ratio),PixelFormat.Format24bppRgb);
            using(var g=Graphics.FromImage(dst))
            {
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                g.DrawImage(src,new Rectangle(0,0,dst.Width,dst.Height),new Rectangle(0,0,src.Width,src.Height),GraphicsUnit.Pixel);
            }
            return dst;
        }

        internal static string ReadStream(TextReader reader,Action<string> report,CancellationToken ct)
        {
            var serializer=new JavaScriptSerializer{MaxJsonLength=131072,RecursionLimit=16};
            var text=new StringBuilder();
            string line;
            var time=System.Diagnostics.Stopwatch.StartNew();
            while((line=reader.ReadLine())!=null){
                ct.ThrowIfCancellationRequested();
                if(!line.StartsWith("data:",StringComparison.Ordinal))continue;
                var json=line.Substring(5).Trim();
                if(json=="[DONE]")break;
                if(json.Length==0)continue;
                var part=serializer.DeserializeObject(json) as Dictionary<string,object>;
                object val;
                if(part==null || !part.TryGetValue("choices",out val))continue;
                var choices=val as object[];
                if(choices==null || choices.Length==0)continue;
                var choice=choices[0] as Dictionary<string,object>;
                if(choice==null || !choice.TryGetValue("delta",out val))continue;
                var delta=val as Dictionary<string,object>;
                if(delta==null || !delta.TryGetValue("content",out val) || !(val is string))continue;
                var chunk=(string)val;if(chunk.Length==0)continue;
                bool first=text.Length==0;
                text.Append(chunk);
                if(text.Length>8000)throw new FormatException("回答过长。");
                if(first || time.ElapsedMilliseconds>=60){report(text.ToString());time.Restart();}
            }
            ct.ThrowIfCancellationRequested();
            if(text.Length==0)throw new InvalidOperationException("DeepSeek 没有返回正文。");
            return text.ToString().Trim();
        }
        public string Complete(string system, string message, Bitmap picture,CancellationToken ct,Action<string> live=null)
        {
            ct.ThrowIfCancellationRequested();
            string key=FindKey();
            if(String.IsNullOrEmpty(key)) throw new InvalidOperationException("没有找到 DSH 的 OpenCode Go 凭据，请先检查 DSH。");
            var serializer=new JavaScriptSerializer {MaxJsonLength=4000000,RecursionLimit=16};
            var content=new List<object>();
            content.Add(new { type="text",text=message });
            if(picture!=null)
            {
                using(var ms=new MemoryStream())
                {
                    picture.Save(ms,ImageFormat.Jpeg);
                    content.Add(new {type="image_url",image_url=new {url="data:image/jpeg;base64,"+Convert.ToBase64String(ms.ToArray())}});
                }
            }
            var payload=new {
                model=Model,stream=live!=null,max_tokens=live==null?260:520,reasoning_effort="off",
                messages=new object[]{new {role="system",content=system},new {role="user",content=content}}
            };
            byte[] body=Encoding.UTF8.GetBytes(serializer.Serialize(payload));
            var req=(HttpWebRequest)WebRequest.Create(Endpoint);
            req.Method="POST";req.ContentType="application/json";req.Accept=live==null?"application/json":"text/event-stream";
            req.UserAgent="DeepDive-Game/1.0";req.AllowAutoRedirect=false;
            req.Proxy=null;
            string proxy=Environment.GetEnvironmentVariable("DEEPDIVE_PROXY");
            if(!String.IsNullOrWhiteSpace(proxy)) req.Proxy=new WebProxy(proxy.Trim());
            req.Timeout=35000;req.ReadWriteTimeout=35000;req.ServicePoint.Expect100Continue=false;
            req.Headers["Authorization"]="Bearer "+key;
            req.Headers["x-opencode-session"]=sessionId;
            req.ContentLength=body.Length;
            using(ct.Register(delegate{req.Abort();}))
            try
            {
                using(Stream stream=req.GetRequestStream()){stream.Write(body,0,body.Length);}
                using(var resp=(HttpWebResponse)req.GetResponse())
                using(var reader=new StreamReader(resp.GetResponseStream(),Encoding.UTF8))
                {
                    ct.ThrowIfCancellationRequested();
                    if(resp.StatusCode!=HttpStatusCode.OK) throw new InvalidOperationException("OpenCode Go 没有返回回答。");
                    if(live!=null && resp.ContentType.StartsWith("text/event-stream",StringComparison.OrdinalIgnoreCase))
                        return ReadStream(reader,live,ct);
                    char[] buf=new char[131072];
                    int n=reader.ReadBlock(buf,0,buf.Length);
                    if(n==0 || n==buf.Length) throw new InvalidOperationException("DeepSeek 返回长度异常。");
                    object parsed=serializer.DeserializeObject(new string(buf,0,n));
                    try
                    {
                        var doc=(Dictionary<string,object>)parsed;
                        var choice=(Dictionary<string,object>)((object[])doc["choices"])[0];
                        var msg=(Dictionary<string,object>)choice["message"];
                        string answer=((string)msg["content"]).Trim();
                        if(String.IsNullOrWhiteSpace(answer)) throw new FormatException();
                        return answer;
                    }
                    catch { throw new InvalidOperationException("DeepSeek 没给出完整答复。"); }
                }
            }
            catch(WebException ex)
            {
                ct.ThrowIfCancellationRequested();
                using(var resp=ex.Response as HttpWebResponse)
                {
                    int code=resp==null?0:(int)resp.StatusCode;
                    if(code==429) throw new InvalidOperationException("OpenCode Go 暂时限流或用量不足，已暂停。");
                    if(code==401 || code==403) throw new InvalidOperationException("OpenCode Go 没有授权，请检查 DSH 的订阅状态。");
                    if(code>0) throw new InvalidOperationException("OpenCode Go 返回 HTTP "+code+"，已暂停。");
                    throw new InvalidOperationException("连接 OpenCode Go 失败（"+ex.Status+"），请稍后再试。");
                }
            }
        }
    }
}
