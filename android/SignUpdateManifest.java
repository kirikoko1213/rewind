import java.nio.file.Path;
import java.security.KeyStore;
import java.security.PrivateKey;
import java.security.Signature;

class SignUpdateManifest {
    private static String required(String name) {
        var value = System.getenv(name);
        if (value == null || value.isEmpty()) {
            throw new IllegalArgumentException("Missing " + name);
        }
        return value;
    }

    public static void main(String[] args) throws Exception {
        if (args.length != 1 || !(args[0].equals("certificate") || args[0].equals("sign"))) {
            throw new IllegalArgumentException("Expected certificate or sign");
        }
        var store = KeyStore.getInstance(
            Path.of(required("REWIND_ANDROID_KEYSTORE")).toFile(),
            required("REWIND_ANDROID_KEYSTORE_PASSWORD").toCharArray()
        );
        var alias = required("REWIND_ANDROID_KEY_ALIAS");
        if (args[0].equals("certificate")) {
            System.out.write(store.getCertificate(alias).getEncoded());
        } else {
            var key = (PrivateKey) store.getKey(alias, required("REWIND_ANDROID_KEY_PASSWORD").toCharArray());
            var algorithm = switch (key.getAlgorithm()) {
                case "RSA" -> "SHA256withRSA";
                case "EC" -> "SHA256withECDSA";
                default -> throw new IllegalArgumentException("Expected an RSA or EC APK signing key");
            };
            var signature = Signature.getInstance(algorithm);
            signature.initSign(key);
            signature.update(System.in.readAllBytes());
            System.out.write(signature.sign());
        }
        System.out.flush();
    }
}
