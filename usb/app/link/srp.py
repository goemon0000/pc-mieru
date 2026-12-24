"""SRP-6a (RFC 5054 group of 3072 bits, SHA-256): both sides prove that they know the 8 digits without sending them.

The proofs also cover the certificate of the connection, so a PC in the middle cannot pass them on."""
import hashlib
import hmac
import secrets

N = int("""
FFFFFFFF FFFFFFFF C90FDAA2 2168C234 C4C6628B 80DC1CD1 29024E08 8A67CC74 020BBEA6 3B139B22 514A0879 8E3404DD
EF9519B3 CD3A431B 302B0A6D F25F1437 4FE1356D 6D51C245 E485B576 625E7EC6 F44C42E9 A637ED6B 0BFF5CB6 F406B7ED
EE386BFB 5A899FA5 AE9F2411 7C4B1FE6 49286651 ECE45B3D C2007CB8 A163BF05 98DA4836 1C55D39A 69163FA8 FD24CF5F
83655D23 DCA3AD96 1C62F356 208552BB 9ED52907 7096966D 670C354E 4ABC9804 F1746C08 CA18217C 32905E46 2E36CE3B
E39E772C 180E8603 9B2783A2 EC07A28F B5C55DF0 6F4C52C9 DE2BCBF6 95581718 3995497C EA956AE5 15D22618 98FA0510
15728E5A 8AAAC42D AD33170D 04507A33 A85521AB DF1CBA64 ECFB8504 58DBEF0A 8AEA7157 5D060C7D B3970F85 A6E1E4C7
ABF5AE8C DB0933D7 1E8C94E0 4A25619D CEE3D226 1AD2EE6B F12FFA06 D98A0864 D8760273 3EC86A64 521F2B18 177B200C
BBE11757 7A615D6C 770988C0 BAD946E2 08E24FA0 74E5AB31 43DB5BFC E0FD108E 4B82D120 A93AD2CA FFFFFFFF FFFFFFFF
""".replace(" ", "").replace("\n", ""), 16)
G, SIZE = 5, 384
USER = b"pcmieru"


def digest(*parts):
    return hashlib.sha256(b"".join(parts)).digest()


def pad(number):
    return number.to_bytes(SIZE, "big")


def number(data):
    return int.from_bytes(data, "big")


K = number(digest(pad(N), pad(G)))


def private(salt, code):
    return number(digest(salt, digest(USER, b":", code.encode("ascii"))))


def proofs(certificate, salt, a_public, b_public, secret):
    """The proof of the client and the proof of the server. certificate is the DER form."""
    key, seen = digest(pad(secret)), digest(certificate)
    client = digest(b"pcmieru-link/1 client", seen, salt, a_public, b_public, key)
    return client, digest(b"pcmieru-link/1 server", seen, a_public, client, key)


class Server:
    """One try of one client."""

    def __init__(self, code, certificate, salt=None, secret=None):
        self.certificate, self.salt = certificate, salt or secrets.token_bytes(16)
        self.verifier = pow(G, private(self.salt, code), N)
        self.secret = secret or number(secrets.token_bytes(32))
        self.public = pad((K * self.verifier + pow(G, self.secret, N)) % N)

    def check(self, a_public, proof):
        """The proof of the server, or None when the client does not know the code."""
        a = number(a_public)
        if len(a_public) != SIZE or not 0 < a < N:
            return None
        u = number(digest(a_public, self.public))
        client, server = proofs(self.certificate, self.salt, a_public, self.public,
                                pow(a * pow(self.verifier, u, N) % N, self.secret, N))
        return server if hmac.compare_digest(client, proof) else None


class Client:
    """The Windows side does this in C#. Here it is for the tests."""

    def __init__(self, code, certificate, secret=None):
        self.code, self.certificate = code, certificate
        self.secret = secret or number(secrets.token_bytes(32))
        self.public = pad(pow(G, self.secret, N))

    def answer(self, salt, b_public):
        """(proof to send, proof to expect)"""
        b = number(b_public)
        u = number(digest(self.public, b_public))
        if len(b_public) != SIZE or not 0 < b < N or not u:
            raise ValueError()
        x = private(salt, self.code)
        return proofs(self.certificate, salt, self.public, b_public,
                      pow((b - K * pow(G, x, N)) % N, self.secret + u * x, N))
