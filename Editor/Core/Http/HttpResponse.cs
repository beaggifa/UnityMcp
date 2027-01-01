using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public sealed class HttpResponse
    {
        public int StatusCode = 200;
        public string Reason = "OK";
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];
        public bool KeepAlive = true;
        public Func<Stream, HttpRequest, CancellationToken, Task> StreamingHandler;

        public bool IsStreaming
        {
            get { return StreamingHandler != null; }
        }

        public static string ReasonFor(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 202: return "Accepted";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 406: return "Not Acceptable";
                case 411: return "Length Required";
                case 413: return "Payload Too Large";
                case 415: return "Unsupported Media Type";
                case 431: return "Request Header Fields Too Large";
                case 500: return "Internal Server Error";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }

        public static HttpResponse Json(int status, JToken token)
        {
            var response = new HttpResponse { StatusCode = status, Reason = ReasonFor(status) };
            response.Headers["Content-Type"] = "application/json; charset=utf-8";
            string text = token == null ? "null" : token.ToString(Formatting.None);
            response.Body = Encoding.UTF8.GetBytes(text);
            return response;
        }

        public static HttpResponse Text(int status, string text, string contentType = null)
        {
            var response = new HttpResponse { StatusCode = status, Reason = ReasonFor(status) };
            response.Headers["Content-Type"] = contentType ?? "text/plain; charset=utf-8";
            response.Body = Encoding.UTF8.GetBytes(text ?? string.Empty);
            return response;
        }

        public static HttpResponse Empty(int status)
        {
            return new HttpResponse { StatusCode = status, Reason = ReasonFor(status), Body = new byte[0] };
        }

        public static HttpResponse Stream(Func<Stream, HttpRequest, CancellationToken, Task> handler)
        {
            var response = new HttpResponse
            {
                StatusCode = 200,
                Reason = "OK",
                StreamingHandler = handler,
                KeepAlive = false
            };
            response.Headers["Content-Type"] = "text/event-stream; charset=utf-8";
            response.Headers["Cache-Control"] = "no-cache, no-transform";
            response.Headers["X-Accel-Buffering"] = "no";
            return response;
        }
    }
}
