using System;
using System.IO;
using System.Net;
using System.Text;

namespace Pisonet.Agent
{
    public static class Http
    {
        public static string Get(string url, string header, string value)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 10000;
            req.ReadWriteTimeout = 15000;
            if (header != null) req.Headers[header] = value;

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return r.ReadToEnd();
                }
            }
            catch (WebException ex)
            {
                if (ex.Response != null)
                {
                    using (StreamReader r = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                    {
                        return r.ReadToEnd();
                    }
                }
                throw;
            }
        }

        public static string Post(string url, string header, string value, string json)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Timeout = 10000;
            req.ReadWriteTimeout = 15000;
            if (header != null) req.Headers[header] = value;

            byte[] bytes = Encoding.UTF8.GetBytes(json ?? "");
            req.ContentLength = bytes.Length;
            using (Stream s = req.GetRequestStream())
            {
                s.Write(bytes, 0, bytes.Length);
            }

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return r.ReadToEnd();
                }
            }
            catch (WebException ex)
            {
                if (ex.Response != null)
                {
                    using (StreamReader r = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                    {
                        return r.ReadToEnd();
                    }
                }
                throw;
            }
        }
    }
}
