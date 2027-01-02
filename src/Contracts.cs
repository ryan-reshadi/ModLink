using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace ModLink
{
    public sealed class Profile
    {
        public string Root { get; set; }
        public string Name { get; set; }
        public string Launcher { get; set; }
        public string Minecraft { get; set; }
        public string Loader { get; set; }
        public string LoaderVersion { get; set; }
        public string InstanceId { get; set; }
        public bool Locked { get; set; }
        public override string ToString() => Name + "  ·  " + Launcher + (Locked ? "  (managed)" : "");
    }

    public sealed class Candidate
    {
        public string Path { get; set; }
        public string Url { get; set; }
        public bool Suggested { get; set; }
        public long Size { get; set; }
        public string MatchedHash { get; set; }
        public CurseReference CurseForge { get; set; }
    }

    public sealed class CurseReference
    {
        public int Project { get; set; }
        public int File { get; set; }
    }

    [DataContract]
    public sealed class PackFile
    {
        [DataMember] public string Path { get; set; }
        [DataMember] public long Size { get; set; }
        [DataMember] public string Sha256 { get; set; }
        [DataMember] public string Source { get; set; }
        [DataMember] public string Url { get; set; }
        [DataMember(EmitDefaultValue=false)] public CurseReference CurseForge { get; set; }
        public string AssetName => "file-" + Sha256 + ".bin";
    }

    public sealed class Manifest
    {
        // Local review state only. Never part of a signed or downloaded manifest.
        internal bool RequiresRules { get; set; }
        internal List<BundleApproval> BundleApprovals { get; } = new List<BundleApproval>();
        public int Format { get; set; } = 1;
        public string PackId { get; set; }
        public int Version { get; set; }
        public string Name { get; set; }
        public string Publisher { get; set; }
        public string Notes { get; set; }
        public string Minecraft { get; set; }
        public string Loader { get; set; }
        public string LoaderVersion { get; set; }
        public List<PackFile> Files { get; set; } = new List<PackFile>();
        public List<AssetBlock> Blocks { get; set; }
    }

    public sealed class Release
    {
        public string Fingerprint { get; set; }
        public string Digest { get; set; }
        public Manifest Manifest { get; set; }
    }

    public static class Json
    {
        public static byte[] Encode<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                return stream.ToArray();
            }
        }

        public static T Decode<T>(byte[] data)
        {
            var quotas = new XmlDictionaryReaderQuotas {
                MaxDepth = 32, MaxStringContentLength = 8388608, MaxArrayLength = 8388608
            };
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(data, quotas))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(reader);
        }

        public static T Read<T>(string path) => Decode<T>(File.ReadAllBytes(path));
        public static void Write<T>(string path,T value) => Files.AtomicWrite(path, Encode(value));
    }

    public static class Files
    {
        public static string Hex(byte[] data) => BitConverter.ToString(data).Replace("-", "").ToLowerInvariant();

        public static string Hash(string path)
        {
            using (var file = File.OpenRead(path))
            using (var hash = SHA256.Create()) return Hex(hash.ComputeHash(file));
        }

        public static string Digest(byte[] bytes)
        {
            using (var hash = SHA256.Create()) return Hex(hash.ComputeHash(bytes));
        }

        public static string Key(string name) => Digest(Encoding.UTF8.GetBytes(name));
        public static void AtomicWrite(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
