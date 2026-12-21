using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace InternetSpeedTest.DataModels;

internal class InternetSpeedJSON
{
    // Root myDeserializedClass = JsonSerializer.Deserialize<Root>(myJsonResponse);
    public class Download
    {
        [JsonPropertyName("bandwidth")]
        public int Bandwidth { get; set; }

        [JsonPropertyName("bytes")]
        public long Bytes { get; set; }

        [JsonPropertyName("elapsed")]
        public int Elapsed { get; set; }

        [JsonPropertyName("latency")]
        public Latency? Latency { get; set; }
    }

    public class Interface
    {
        [JsonPropertyName("internalIp")]
        public required string InternalIp { get; set; }

        [JsonPropertyName("name")]
        public required string Name { get; set; }

        [JsonPropertyName("macAddr")]
        public required string MacAddr { get; set; }

        [JsonPropertyName("isVpn")]
        public bool IsVpn { get; set; }

        [JsonPropertyName("externalIp")]
        public required string ExternalIp { get; set; }
    }

    public class Latency
    {
        [JsonPropertyName("iqm")]
        public double Iqm { get; set; }

        [JsonPropertyName("low")]
        public double Low { get; set; }

        [JsonPropertyName("high")]
        public double High { get; set; }

        [JsonPropertyName("jitter")]
        public double Jitter { get; set; }
    }

    public class Ping
    {
        [JsonPropertyName("jitter")]
        public double Jitter { get; set; }

        [JsonPropertyName("latency")]
        public double Latency { get; set; }

        [JsonPropertyName("low")]
        public double Low { get; set; }

        [JsonPropertyName("high")]
        public double High { get; set; }
    }

    public class Result
    {
        [JsonPropertyName("id")]
        public required string Id { get; set; }

        /// <summary>Ookla omits this when it cannot upload the result to speedtest.net.</summary>
        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("persisted")]
        public bool Persisted { get; set; }
    }

    public class Root
    {
        [JsonPropertyName("type")]
        public required string Type { get; set; }

        [JsonPropertyName("timestamp")]
        public required DateTime Timestamp { get; set; }

        [JsonPropertyName("ping")]
        public required Ping Ping { get; set; }

        [JsonPropertyName("download")]
        public required Download Download { get; set; }

        [JsonPropertyName("upload")]
        public required Upload Upload { get; set; }

        [JsonPropertyName("isp")]
        public required string Isp { get; set; }

        [JsonPropertyName("interface")]
        public required Interface Interface { get; set; }

        [JsonPropertyName("server")]
        public required Server Server { get; set; }

        [JsonPropertyName("result")]
        public required Result Result { get; set; }

        /// <summary>Per-measurement outcome. Absent for Ookla output.</summary>
        [JsonPropertyName("status")]
        public Status? Status { get; set; }
    }

    public class Status
    {
        [JsonPropertyName("downloadOk")]
        public bool DownloadOk { get; set; }

        [JsonPropertyName("uploadOk")]
        public bool UploadOk { get; set; }

        [JsonPropertyName("uploadErrors")]
        public int UploadErrors { get; set; }
    }

    public class Server
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("host")]
        public required string Host { get; set; }

        [JsonPropertyName("port")]
        public int Port { get; set; }

        [JsonPropertyName("name")]
        public required string Name { get; set; }

        [JsonPropertyName("location")]
        public required string Location { get; set; }

        [JsonPropertyName("country")]
        public required string Country { get; set; }

        [JsonPropertyName("ip")]
        public required string Ip { get; set; }
    }

    public class Upload
    {
        [JsonPropertyName("bandwidth")]
        public int Bandwidth { get; set; }

        [JsonPropertyName("bytes")]
        public long Bytes { get; set; }

        [JsonPropertyName("elapsed")]
        public int Elapsed { get; set; }

        [JsonPropertyName("latency")]
        public Latency? Latency { get; set; }
    }


}
