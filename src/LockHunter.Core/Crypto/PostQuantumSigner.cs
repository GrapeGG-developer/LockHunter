using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace LockHunter.Core.Crypto;

/// <summary>
/// Постквантовая подпись ML-DSA-87 (Dilithium-5, NIST FIPS 204, уровень 5).
/// Используется для подписи контейнера .hunter и сообщений релея.
/// BouncyCastle 2.7: параметры <c>MLDsaParameters.ml_dsa_87</c>,
/// ключи создаются через <c>FromEncoding</c>/<c>FromSeed</c>, сингер — <c>MLDsaSigner(params, deterministic)</c>.
/// </summary>
public sealed class PostQuantumSigner : IDisposable
{
    public const string AlgorithmName = "ML-DSA-87";
    public const int PublicKeySize = 2592;   // ML-DSA-87: rho(32) + t1
    public const int PrivateKeySize = 4896;  // ML-DSA-87 expanded encoding
    public const int SignatureSize = 4627;   // ML-DSA-87 (max)

    private static readonly MLDsaParameters Params = MLDsaParameters.ml_dsa_87;

    private readonly MLDsaSigner _signer = new(Params, deterministic: false);

    public (byte[] PublicKey, byte[] PrivateKey) GenerateKeyPair()
    {
        var gen = new MLDsaKeyPairGenerator();
        gen.Init(new MLDsaKeyGenerationParameters(new SecureRandom(), Params));
        var kp = gen.GenerateKeyPair();
        var pub = (MLDsaPublicKeyParameters)kp.Public;
        var priv = (MLDsaPrivateKeyParameters)kp.Private;
        return (pub.GetEncoded(), priv.GetEncoded());
    }

    public byte[] Sign(byte[] privateKey, ReadOnlySpan<byte> data)
    {
        // Поднимаем расширенную кодировку (4896 байт), которую отдаёт GetEncoded()
        var priv = MLDsaPrivateKeyParameters.FromEncoding(Params, privateKey);
        _signer.Init(true, priv);
        _signer.BlockUpdate(data);
        return _signer.GenerateSignature();
    }

    public bool Verify(byte[] publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        try
        {
            var pub = MLDsaPublicKeyParameters.FromEncoding(Params, publicKey);
            _signer.Init(false, pub);
            _signer.BlockUpdate(data);
            return _signer.VerifySignature(signature.ToArray());
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => _signer.Reset();
}
