using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace TSP.Shared;


// Prosty protokół auto-discovery oparty na UDP broadcast.
// Master co kilka sekund rozgłasza swój adres w sieci LAN.
// Worker nasłuchuje i automatycznie się rejestruje.

public static class DiscoveryProtocol
{
    public const int DiscoveryPort = 9999;
    public const string MessageType = "MASTER_ANNOUNCE";

    public class AnnounceMessage
    {
        public string Type { get; set; } = MessageType;
        public string Address { get; set; } = "";
        public int Port { get; set; }
    }
    
    // Wykrywa lokalny adres IP w sieci LAN (trick z UDP connect).
    public static string GetLocalLanIp()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 80);
            var endpoint = socket.LocalEndPoint as IPEndPoint;
            return endpoint?.Address.ToString() ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }


    public static byte[] Serialize(AnnounceMessage msg)
    {
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg));
    }


    public static AnnounceMessage? Deserialize(byte[] data, int length)
    {
        try
        {
            var json = Encoding.UTF8.GetString(data, 0, length);
            var msg = JsonSerializer.Deserialize<AnnounceMessage>(json);
            if (msg?.Type == MessageType) return msg;
        }
        catch { }
        return null;
    }
}