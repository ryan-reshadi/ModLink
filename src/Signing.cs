using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ModLink
{
    public sealed class SignedPack
    {
        public string Key { get; set; }
        public string Payload { get; set; }
        public string Signature { get; set; }
    }

    public static class Signing
    {
        const string KeyName = "publisher.dpapi";
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ModLink publisher v1");
        public static byte[] Sign(string stateRoot, Manifest manifest)
        {
            Policy.Validate(manifest);
            byte[] data = Json.Encode(manifest);
            string key = Path.Combine(stateRoot, KeyName);
            Directory.CreateDirectory(stateRoot);
            Policy.RejectLinks(key);
            using (var rsa = new RSACng())
            {
                if (!File.Exists(key))
                {
                    rsa.KeySize = 3072;
                    byte[] raw = rsa.Key.Export(CngKeyBlobFormat.GenericPrivateBlob);
                    try
                    {
                        byte[] encrypted = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
                        using (var writer = new FileStream(key,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            writer.Write(encrypted,0,encrypted.Length);
                    }
                    finally { Array.Clear(raw, 0, raw.Length); }
                }
                byte[] secret = ProtectedData.Unprotect(File.ReadAllBytes(key),Entropy,DataProtectionScope.CurrentUser);
                try
                {
                    using (var privateKey = CngKey.Import(secret, CngKeyBlobFormat.GenericPrivateBlob))
                    using (var signer = new RSACng(privateKey))
                    {
                        var packet = Json.Encode(new SignedPack {
                            Key = Convert.ToBase64String(signer.ExportParameters(false).Modulus),
                            Payload = Convert.ToBase64String(data),
                            Signature = Convert.ToBase64String(signer.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                        });
                        if (packet.Length > Policy.MaxManifest) throw new InvalidDataException("Manifest exceeds 4 MiB.");
                        return packet;
                    }
                }
                finally { Array.Clear(secret,0,secret.Length); }
            }
        }

        public static Release Verify(byte[] envelope)
        {
            if (envelope==null || envelope.Length==0 || envelope.Length>Policy.MaxManifest)
                throw new InvalidDataException("Invalid manifest size.");
            var packet = Json.Decode<SignedPack>(envelope);
            if (packet?.Key==null || packet.Payload==null || packet.Signature==null)
                throw new InvalidDataException("Select a signed ModLink pack.json.");
            byte[] modulus = Convert.FromBase64String(packet.Key);
            byte[] payload = Convert.FromBase64String(packet.Payload);
            byte[] sig = Convert.FromBase64String(packet.Signature);
            if (modulus.Length!=384 || sig.Length!=384) throw new InvalidDataException("Unsupported public key or signature.");
            using (var rsa = new RSACng())
            {
                rsa.ImportParameters(new RSAParameters { Modulus=modulus, Exponent=new byte[]{1,0,1} });
                if (!rsa.VerifyData(payload,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                    throw new InvalidDataException("Signature verification failed. Get a fresh release from the publisher.");
            }
            var manifest = Json.Decode<Manifest>(payload);
            Policy.Validate(manifest);
            return new Release { Manifest=manifest, Fingerprint=Files.Digest(modulus), Digest=Files.Digest(payload) };
        }

        public static Release Open(string path)
        {
            Policy.RejectLinks(path);
            if (new FileInfo(path).Length>Policy.MaxManifest) throw new InvalidDataException("Manifest exceeds 4 MiB.");
            return Verify(File.ReadAllBytes(path));
        }
    }
}
