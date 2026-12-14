using System.Security.Cryptography;

// Firma degli installer di SnapEight (ECDSA P-256, SHA-256, firma IEEE P1363 di 64 byte).
// La chiave privata resta fuori dal repository; la pubblica è la costante UpdateChecker.PublicKey.
//   dotnet run --project tools/SignRelease -- keygen          crea la chiave (una volta sola)
//   dotnet run --project tools/SignRelease -- pubkey          stampa la chiave pubblica
//   dotnet run --project tools/SignRelease -- sign <file>     scrive <file>.sig

string keyPath = Environment.GetEnvironmentVariable("SNAPEIGHT_SIGNING_KEY")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".snapeight", "release-signing-key.pem");

switch (args.FirstOrDefault())
{
    case "keygen":
    {
        if (File.Exists(keyPath))
        {
            Console.Error.WriteLine("La chiave esiste già, non la sovrascrivo: " + keyPath);
            return 1;
        }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
        Console.WriteLine("Chiave privata creata: " + keyPath);
        Console.WriteLine("Copiala in un posto sicuro (per esempio un gestore di password): senza, gli aggiornamenti futuri non si possono firmare.");
        Console.WriteLine("Chiave pubblica per UpdateChecker.PublicKey:");
        Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        return 0;
    }
    case "pubkey":
    {
        using var key = LoadKey();
        Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        return 0;
    }
    case "sign" when args.Length == 2 && File.Exists(args[1]):
    {
        using var key = LoadKey();
        byte[] data = File.ReadAllBytes(args[1]);
        byte[] signature = key.SignData(data, HashAlgorithmName.SHA256);
        // Controllo con la sola chiave pubblica, come farà il programma
        using var check = ECDsa.Create();
        check.ImportSubjectPublicKeyInfo(key.ExportSubjectPublicKeyInfo(), out _);
        if (!check.VerifyData(data, signature, HashAlgorithmName.SHA256))
        {
            Console.Error.WriteLine("La firma appena creata non si verifica: niente file .sig");
            return 1;
        }
        File.WriteAllBytes(args[1] + ".sig", signature);
        Console.WriteLine("Firma scritta: " + args[1] + ".sig");
        return 0;
    }
    default:
        Console.Error.WriteLine("Uso: keygen | pubkey | sign <file>");
        return 2;
}

ECDsa LoadKey()
{
    if (!File.Exists(keyPath)) throw new FileNotFoundException("Chiave privata non trovata (keygen la crea)", keyPath);
    var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(keyPath));
    return key;
}
