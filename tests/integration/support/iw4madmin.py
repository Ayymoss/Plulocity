"""Who has rights in an IW4MAdmin that is being tested, straight in its database."""
import base64, glob, hashlib, sqlite3, subprocess, tempfile


def make_owner(container, name, password):
    """In the game, only somebody whose id is certain becomes an owner or sets a password, and nobody has checked those of emulated players. Returns their number. IW4MAdmin is started again for it."""
    salt = "5000." + base64.b64encode(b"0123456789abcdef").decode(); key = base64.b64encode(hashlib.pbkdf2_hmac("sha1", password.encode(), salt.encode(), 5000, 64)).decode()
    docker = lambda *command: subprocess.run(["docker", *command], check=True, capture_output=True)
    docker("stop", "-t", "20", container)
    with tempfile.TemporaryDirectory() as files:
        docker("cp", "-q", f"{container}:/app/Database/.", files); database = sqlite3.connect(f"{files}/Database.db")
        number, = database.execute("select c.ClientId from EFClients c join EFAlias a on a.AliasId = c.CurrentAliasId where a.Name = ?", (name,)).fetchone()
        database.execute("update EFClients set Level = 6, Password = ?, PasswordSalt = ? where ClientId = ?", (key, salt, number)); database.commit(); database.execute("pragma wal_checkpoint(truncate)")
        for f in glob.glob(f"{files}/Database.db*"): docker("cp", "-q", f, f"{container}:/app/Database/")
        database.close()
    docker("start", container); return number
