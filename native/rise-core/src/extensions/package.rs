//! Signed extension packages. `signature.sig` is an RSA signature over the bytes of
//! `manifest.json`, and that lists the SHA-256 of every other file, so one signature covers the
//! whole package. An extension's folder is written only from files that were checked, and checked
//! again before its code is loaded.

use std::collections::{HashMap, HashSet};
use std::fmt;
use std::fs::{self, File};
use std::io::{self, Read, Seek, Write as _};
use std::path::Path;

use rsa::pkcs1v15::{Signature, VerifyingKey};
use rsa::pkcs8::DecodePublicKey;
use rsa::signature::Verifier;
use rsa::RsaPublicKey;
use serde::de::{self, Deserializer, MapAccess, Visitor};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use walkdir::WalkDir;

use super::archive::Archive;
use crate::error::{CoreError, CoreResult};
use crate::text::{case_key, same_ignoring_case};

pub const MANIFEST: &str = "manifest.json";
pub const SIGNATURE: &str = "signature.sig";
const MOST_CONTROL_BYTES: u64 = 4 * 1024 * 1024;

/// The public half of the key that releases are signed with (RSA 2048, SubjectPublicKeyInfo).
const RELEASE_KEY: &[u8] = include_bytes!("release-key.der");

/// Names Windows keeps for devices, with any extension.
const DEVICES: [&str; 4] = ["CON", "PRN", "AUX", "NUL"];

fn refused<T>(reason: impl Into<String>) -> CoreResult<T> {
    Err(CoreError::Refused(reason.into()))
}

/// Whose signature is good.
#[derive(Debug, Clone)]
pub struct Signer(VerifyingKey<Sha256>);

impl Signer {
    /// The one who signs the releases.
    pub fn release() -> CoreResult<Self> {
        Self::new(RELEASE_KEY)
    }

    /// `key` is a public key as SubjectPublicKeyInfo.
    pub fn new(key: &[u8]) -> CoreResult<Self> {
        RsaPublicKey::from_public_key_der(key)
            .map(|key| Self(VerifyingKey::new(key)))
            .map_err(|error| CoreError::parse("signing key", &error))
    }

    fn has_signed(&self, bytes: &[u8], signature: &[u8]) -> bool {
        Signature::try_from(signature)
            .is_ok_and(|signature| self.0.verify(bytes, &signature).is_ok())
    }
}

/// A manifest with a good signature, and the files it lists.
#[derive(Debug, Clone)]
pub struct Verified {
    pub manifest: Vec<u8>,
    signature: Vec<u8>,
    /// Hashes in lower case, by [`case_key`] of the name: names that differ only in case are one
    /// file on Windows and macOS.
    files: HashMap<String, String>,
}

/// The files a manifest lists, as they are written: a name that comes twice is kept twice.
#[derive(Default)]
struct Listed(Vec<(String, String)>);

impl<'de> Deserialize<'de> for Listed {
    fn deserialize<D: Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        struct Pairs;
        impl<'de> Visitor<'de> for Pairs {
            type Value = Listed;

            fn expecting(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
                f.write_str("file names and their hashes")
            }

            fn visit_map<A: MapAccess<'de>>(self, mut map: A) -> Result<Listed, A::Error> {
                let mut pairs = Vec::new();
                while let Some(pair) = map.next_entry()? {
                    pairs.push(pair);
                }
                Ok(Listed(pairs))
            }

            fn visit_unit<E: de::Error>(self) -> Result<Listed, E> {
                Err(E::invalid_type(de::Unexpected::Unit, &self))
            }
        }
        deserializer.deserialize_map(Pairs)
    }
}

impl Verified {
    fn new(manifest: Vec<u8>, signature: Vec<u8>, signer: &Signer) -> CoreResult<Self> {
        #[derive(Deserialize)]
        struct Contents {
            #[serde(default)]
            entry: String,
            #[serde(default)]
            files: Listed,
        }

        if !signer.has_signed(&manifest, &signature) {
            return refused("The package signature is invalid.");
        }
        // What was signed is trusted. It is still checked, so that a mistake in a signed package
        // cannot put a file where the manifest or the signature belongs.
        let contents: Contents = match serde_json::from_slice(&manifest) {
            Ok(contents) => contents,
            Err(error) => return refused(format!("The manifest is not valid: {error}.")),
        };
        let mut files = HashMap::new();
        for (name, hash) in contents.files.0 {
            if !is_safe_path(&name) || is_control_file(&name) {
                return refused(format!("The manifest lists an unsafe path: '{name}'."));
            }
            if files
                .insert(case_key(&name), hash.to_ascii_lowercase())
                .is_some()
            {
                return refused(format!("The manifest lists '{name}' more than once."));
            }
        }
        // What the player loads must be one of the signed files: at the root, or under
        // `arch/<system>/`.
        let entry = case_key(&contents.entry);
        let under = format!("/{entry}");
        let is_entry =
            |name: &String| *name == entry || (is_arch_path(name) && name.ends_with(&under));
        if entry.is_empty() || !files.keys().any(is_entry) {
            return refused(format!(
                "The package's entry '{}' is not listed in the signed manifest.",
                contents.entry
            ));
        }
        Ok(Self {
            manifest,
            signature,
            files,
        })
    }

    fn check(&self, name: &str, hash: &str) -> CoreResult<()> {
        match self.files.get(&case_key(name)) {
            None => refused(format!("'{name}' is not listed in the signed manifest.")),
            Some(expected) if expected == hash => Ok(()),
            Some(_) => refused(format!("'{name}' has been modified.")),
        }
    }
}

fn is_control_file(name: &str) -> bool {
    [MANIFEST, SIGNATURE]
        .iter()
        .any(|control| same_ignoring_case(control, name))
}

/// Whether a file is a build for one kind of processor.
pub(super) fn is_arch_path(name: &str) -> bool {
    name.get(..5)
        .is_some_and(|start| start.eq_ignore_ascii_case("arch/"))
}

/// A relative path of plain file names joined by `/`, which no system turns into another file: no
/// `..`, backslashes, drives or streams, trailing dots or spaces, or device names.
fn is_safe_path(path: &str) -> bool {
    path.split('/').all(is_safe_name)
}

fn is_safe_name(name: &str) -> bool {
    let is_bad = |c: char| c.is_control() || r#"\:<>"|?*"#.contains(c);
    if name.is_empty()
        || name.contains(is_bad)
        || name.ends_with(['.', ' '])
        || name.starts_with(' ')
    {
        return false;
    }
    let stem = name.split('.').next().unwrap_or("").trim_end();
    let stem = stem.to_uppercase();
    let is_port = ["COM", "LPT"].iter().any(|port| {
        stem.strip_prefix(port).is_some_and(|rest| {
            let mut rest = rest.chars();
            let is_number = |c: char| c.is_ascii_digit() || "¹²³".contains(c);
            rest.next().is_some_and(is_number) && rest.next().is_none()
        })
    });
    !is_port && !DEVICES.contains(&stem.as_str())
}

pub(crate) fn hex(digest: impl AsRef<[u8]>) -> String {
    use fmt::Write as _;
    digest.as_ref().iter().fold(String::new(), |mut hex, byte| {
        let _ = write!(hex, "{byte:02x}");
        hex
    })
}

/// An opened package. Nothing in it is trusted before [`Package::verify`].
pub struct Package<R>(Archive<R>);

impl<R> fmt::Debug for Package<R> {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("Package")
    }
}

fn unreadable(error: &io::Error) -> CoreError {
    CoreError::Refused(format!("The package could not be read. {error}"))
}

impl Package<io::BufReader<File>> {
    pub fn open(path: &Path) -> CoreResult<Self> {
        let file = File::open(path).map_err(|e| CoreError::io(path, e))?;
        Self::read(io::BufReader::new(file))
    }
}

impl<R: Read + Seek> Package<R> {
    pub fn read(source: R) -> CoreResult<Self> {
        Archive::open(source).map(Self).map_err(|e| unreadable(&e))
    }

    /// Whether it has builds for more than one kind of processor.
    pub fn has_arch_layout(&self) -> bool {
        self.0.entries().iter().any(|e| is_arch_path(&e.name))
    }

    /// The bytes of the first file of this exact name.
    pub fn file(&mut self, name: &str) -> CoreResult<Option<Vec<u8>>> {
        let Some(index) = self.0.entries().iter().position(|e| e.name == name) else {
            return Ok(None);
        };
        let bytes = self.0.bytes(index, MOST_CONTROL_BYTES);
        bytes.map(Some).map_err(|e| unreadable(&e))
    }

    /// Checks the signature, that every file in the package is listed with the hash it has, and
    /// that no two of them would be one file on disk.
    pub fn verify(&mut self, signer: &Signer) -> CoreResult<Verified> {
        let mut names = HashSet::new();
        for entry in self.0.entries().iter().filter(|e| !e.is_folder()) {
            if !is_safe_path(&entry.name) {
                return refused(format!(
                    "The package contains an unsafe path: '{}'.",
                    entry.name
                ));
            }
            if !names.insert(case_key(&entry.name)) {
                return refused(format!(
                    "The package contains '{}' more than once.",
                    entry.name
                ));
            }
        }
        let Some(manifest) = self.file(MANIFEST)? else {
            return refused("The package isn't a valid .rmpx extension.");
        };
        let Some(signature) = self.file(SIGNATURE)? else {
            return refused("The package is not signed.");
        };
        let verified = Verified::new(manifest, signature, signer)?;
        self.payload(|archive, index, name| {
            let mut hasher = Sha256::new();
            archive
                .read(index, &mut hasher)
                .map_err(|e| unreadable(&e))?;
            verified.check(name, &hex(hasher.finalize()))
        })?;
        Ok(verified)
    }

    /// Writes a package that was checked into an empty folder. Each file is checked again, so that
    /// a package changed in between writes nothing that was not signed.
    pub fn extract(&mut self, verified: &Verified, folder: &Path) -> CoreResult<()> {
        write_new(&folder.join(MANIFEST), &verified.manifest)?;
        write_new(&folder.join(SIGNATURE), &verified.signature)?;
        self.payload(|archive, index, name| {
            let mut bytes = Vec::new();
            archive
                .read(index, &mut bytes)
                .map_err(|e| unreadable(&e))?;
            verified.check(name, &hex(Sha256::digest(&bytes)))?;
            // The name was checked with the rest of the manifest.
            write_new(&folder.join(name), &bytes)
        })
    }

    fn payload(
        &mut self,
        mut each: impl FnMut(&mut Archive<R>, usize, &str) -> CoreResult<()>,
    ) -> CoreResult<()> {
        for index in 0..self.0.entries().len() {
            let entry = &self.0.entries()[index];
            if !entry.is_folder() && !is_control_file(&entry.name) {
                let name = entry.name.clone();
                each(&mut self.0, index, &name)?;
            }
        }
        Ok(())
    }
}

/// Fails when the file is there already, rather than replace what was written before.
fn write_new(path: &Path, bytes: &[u8]) -> CoreResult<()> {
    let write = || {
        if let Some(folder) = path.parent() {
            fs::create_dir_all(folder)?;
        }
        File::create_new(path)?.write_all(bytes)
    };
    write().map_err(|e| CoreError::io(path, e))
}

/// Checks an extension's folder before its code is loaded: the signature, and that every file in it
/// is listed with the hash it has. Listed files may be missing, as builds for other processors are.
pub fn verify_folder(folder: &Path, signer: &Signer) -> CoreResult<Verified> {
    let control = |name: &str, reason: &str| match fs::read(folder.join(name)) {
        Ok(bytes) => Ok(bytes),
        Err(error) if error.kind() == io::ErrorKind::NotFound => refused(reason),
        Err(error) => Err(CoreError::io(folder.join(name), error)),
    };
    let manifest = control(MANIFEST, "The extension has no manifest.")?;
    let signature = control(SIGNATURE, "The extension is not signed.")?;
    let verified = Verified::new(manifest, signature, signer)?;
    for item in WalkDir::new(folder).min_depth(1) {
        let item = item.map_err(|e| CoreError::io(folder, e.into()))?;
        if item.file_type().is_dir() {
            continue;
        }
        let path = item.path();
        let inner = path.strip_prefix(folder).unwrap_or(path);
        let parts: Vec<_> = inner.iter().map(|part| part.to_string_lossy()).collect();
        let name = parts.join("/");
        if is_control_file(&name) {
            continue;
        }
        // Hashed as it is read: some are tens of megabytes.
        let hash = File::open(path).and_then(|mut file| {
            let mut hasher = Sha256::new();
            io::copy(&mut file, &mut hasher)?;
            Ok(hex(hasher.finalize()))
        });
        verified.check(&name, &hash.map_err(|e| CoreError::io(path, e))?)?;
    }
    Ok(verified)
}

#[cfg(test)]
pub(super) mod tests {
    use std::io::Cursor;
    use std::path::PathBuf;
    use std::sync::OnceLock;

    use rsa::pkcs1v15::SigningKey;
    use rsa::pkcs8::EncodePublicKey;
    use rsa::signature::{SignatureEncoding, Signer as _};
    use rsa::RsaPrivateKey;

    use super::super::archive::tests::zip;
    use super::*;

    const ENTRY: &str = "Sample.dll";
    const GOOD: &[u8] = b"MZ signed extension";
    const EVIL: &[u8] = b"MZ unsigned payload";

    fn key() -> &'static RsaPrivateKey {
        static KEY: OnceLock<RsaPrivateKey> = OnceLock::new();
        // Short, so that making it takes no time.
        KEY.get_or_init(|| RsaPrivateKey::new(&mut rsa::rand_core::OsRng, 1024).expect("key"))
    }

    pub fn signer() -> Signer {
        let key = key().to_public_key().to_public_key_der().expect("der");
        Signer::new(key.as_bytes()).expect("signer")
    }

    pub fn manifest(entry: &str, files: &[(&str, &[u8])]) -> Vec<u8> {
        manifest_of("sample", "1.0.0", entry, files)
    }

    fn manifest_of(id: &str, version: &str, entry: &str, files: &[(&str, &[u8])]) -> Vec<u8> {
        let files: Vec<_> = files
            .iter()
            .map(|(name, bytes)| {
                // Hashes are read in either case.
                let hash = hex(Sha256::digest(bytes)).to_uppercase();
                format!("\"{name}\":\"{hash}\"")
            })
            .collect();
        format!(
            r#"{{"id":"{id}","name":"Sample","version":"{version}","apiVersion":2,"entry":"{entry}","files":{{{}}}}}"#,
            files.join(",")
        )
        .into_bytes()
    }

    pub fn sign(bytes: &[u8]) -> Vec<u8> {
        SigningKey::<Sha256>::new(key().clone())
            .sign(bytes)
            .to_vec()
    }

    /// A good package of one file.
    pub fn package(id: &str, version: &str) -> Vec<u8> {
        let manifest = manifest_of(id, version, ENTRY, &[(ENTRY, GOOD)]);
        let signature = sign(&manifest);
        zip(&[
            (MANIFEST, &manifest),
            (SIGNATURE, &signature),
            (ENTRY, GOOD),
        ])
    }

    pub struct Folder(pub PathBuf);

    impl Folder {
        pub fn new(name: &str) -> Self {
            let folder = format!("rise-packages-{}-{name}", std::process::id());
            let folder = std::env::temp_dir().join(folder);
            let _ = fs::remove_dir_all(&folder);
            Self(folder)
        }
    }

    impl Drop for Folder {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn install(files: &[(&str, &[u8])], folder: &Path) -> CoreResult<Verified> {
        let mut package = Package::read(Cursor::new(zip(files)))?;
        let verified = package.verify(&signer())?;
        package.extract(&verified, folder)?;
        Ok(verified)
    }

    /// Changes a good package, which must then be refused with nothing written.
    #[track_caller]
    fn assert_refused(name: &str, change: impl FnOnce(&mut Vec<(&'static str, Vec<u8>)>)) {
        let folder = Folder::new(name);
        let manifest = manifest(ENTRY, &[(ENTRY, GOOD)]);
        let signature = sign(&manifest);
        let mut files = vec![
            (MANIFEST, manifest),
            (SIGNATURE, signature),
            (ENTRY, GOOD.to_vec()),
        ];
        change(&mut files);
        let files: Vec<_> = files
            .iter()
            .map(|(name, b)| (*name, b.as_slice()))
            .collect();
        let result = install(&files, &folder.0);
        assert!(matches!(result, Err(CoreError::Refused(_))), "{result:?}");
        assert!(!folder.0.exists());
    }

    fn forged(entry: &str) -> Vec<u8> {
        manifest(entry, &[(entry, EVIL)])
    }

    #[test]
    fn a_signed_package_is_installed_and_checked_again() {
        let folder = Folder::new("good");
        let manifest = manifest(ENTRY, &[(ENTRY, GOOD)]);
        let signature = sign(&manifest);
        let files: &[(&str, &[u8])] = &[
            (MANIFEST, &manifest),
            (SIGNATURE, &signature),
            (ENTRY, GOOD),
        ];
        install(files, &folder.0).expect("install");
        assert_eq!(fs::read(folder.0.join(ENTRY)).expect("file"), GOOD);
        assert_eq!(fs::read(folder.0.join(MANIFEST)).expect("file"), manifest);
        verify_folder(&folder.0, &signer()).expect("verify");
        assert!(
            install(files, &folder.0).is_err(),
            "never writes over a file"
        );

        fs::write(folder.0.join("Extra.dll"), EVIL).expect("write");
        assert!(verify_folder(&folder.0, &signer()).is_err(), "added file");
        fs::remove_file(folder.0.join("Extra.dll")).expect("remove");
        fs::write(folder.0.join(ENTRY), EVIL).expect("write");
        assert!(verify_folder(&folder.0, &signer()).is_err(), "changed file");
        fs::write(folder.0.join(ENTRY), GOOD).expect("write");
        fs::write(folder.0.join(MANIFEST), forged(SIGNATURE)).expect("write");
        assert!(verify_folder(&folder.0, &signer()).is_err(), "manifest");
        fs::remove_file(folder.0.join(SIGNATURE)).expect("remove");
        assert!(verify_folder(&folder.0, &signer()).is_err(), "unsigned");
    }

    #[test]
    fn names_that_come_twice_are_refused() {
        assert_refused("manifest-twice", |files| {
            files.push((MANIFEST, forged(SIGNATURE)));
        });
        assert_refused("manifest-case", |files| {
            files.push(("MANIFEST.JSON", forged(SIGNATURE)));
        });
        // A forged manifest that names the signature as the code to load, and code in its place.
        assert_refused("hidden-code", |files| {
            files.extend([
                ("MANIFEST.JSON", forged(SIGNATURE)),
                ("SIGNATURE.SIG", EVIL.to_vec()),
            ]);
        });
        assert_refused("signature-twice", |files| {
            files.push((SIGNATURE, EVIL.to_vec()));
        });
        assert_refused("only-case", |files| files[0].0 = "Manifest.json");
        assert_refused("payload-case", |files| {
            files.push(("SAMPLE.DLL", EVIL.to_vec()));
        });
    }

    #[test]
    fn names_a_system_would_change_are_refused() {
        for (index, name) in [
            "manifest.json.",
            "manifest.json ",
            " a.dll",
            "signature.sig::$DATA",
            r"sub\..\manifest.json",
            "../escape.dll",
            "a/../../escape.dll",
            "/root.dll",
            "a//b.dll",
            "C:/x.dll",
            "NUL.dll",
            "sub/com1.txt",
            "lpt².dll",
            "a\u{1}.dll",
        ]
        .into_iter()
        .enumerate()
        {
            assert_refused(&format!("name-{index}"), |files| {
                files.push((name, EVIL.to_vec()));
            });
        }
        for name in [
            "a.dll",
            "arch/win-x64/a b.dll",
            "computer.dll",
            "COM.dll",
            "com12",
        ] {
            assert!(is_safe_path(name), "{name}");
        }
    }

    #[test]
    fn changed_and_unlisted_files_are_refused() {
        assert_refused("unlisted", |files| files.push(("Extra.dll", EVIL.to_vec())));
        assert_refused("changed", |files| files[2].1 = EVIL.to_vec());
        assert_refused("no-signature", |files| {
            files.remove(1);
        });
        assert_refused("bad-signature", |files| files[1].1 = EVIL.to_vec());
        assert_refused("empty-signature", |files| files[1].1 = Vec::new());
        assert_refused("no-manifest", |files| {
            files.remove(0);
        });
        assert_refused("forged", |files| {
            files[0].1 = forged(ENTRY);
            files[2].1 = EVIL.to_vec();
        });
    }

    #[test]
    fn mistakes_in_a_signed_manifest_are_refused() {
        let hash = hex(Sha256::digest(GOOD));
        for (index, manifest) in [
            String::from_utf8(manifest("Other.dll", &[(ENTRY, GOOD)])).expect("text"),
            format!(
                r#"{{"entry":"{ENTRY}","files":{{"{ENTRY}":"{hash}","SIGNATURE.SIG":"{hash}"}}}}"#
            ),
            format!(
                r#"{{"entry":"{ENTRY}","files":{{"{ENTRY}":"{hash}","sample.DLL":"{hash}"}}}}"#
            ),
            format!(r#"{{"entry":"{ENTRY}","files":{{"{ENTRY}":"{hash}","../x":"{hash}"}}}}"#),
            format!(r#"{{"entry":"{ENTRY}","files":{{"{ENTRY}":7}}}}"#),
            format!(r#"{{"entry":"{ENTRY}","files":null}}"#),
            format!(r#"{{"entry":"{ENTRY}"}}"#),
            format!(r#"{{"files":{{"{ENTRY}":"{hash}"}}}}"#),
            "[]".to_owned(),
            "not json".to_owned(),
        ]
        .into_iter()
        .enumerate()
        {
            let signature = sign(manifest.as_bytes());
            assert_refused(&format!("mistake-{index}"), |files| {
                files[0].1 = manifest.into_bytes();
                files[1].1 = signature;
            });
        }
    }

    #[test]
    fn builds_for_other_processors_may_be_missing() {
        let folder = Folder::new("arch");
        let (own, other) = ("arch/win-arm64/Sample.dll", "arch/win-x64/Sample.dll");
        let hash = hex(Sha256::digest(GOOD));
        let manifest =
            format!(r#"{{"entry":"{ENTRY}","files":{{"{own}":"{hash}","{other}":"{hash}"}}}}"#);
        let signature = sign(manifest.as_bytes());
        let files: &[(&str, &[u8])] = &[
            (MANIFEST, manifest.as_bytes()),
            (SIGNATURE, &signature),
            (own, GOOD),
            (other, GOOD),
        ];
        install(files, &folder.0).expect("install");
        fs::remove_dir_all(folder.0.join("arch").join("win-x64")).expect("remove");
        verify_folder(&folder.0, &signer()).expect("verify");
        fs::write(folder.0.join(own), EVIL).expect("write");
        assert!(verify_folder(&folder.0, &signer()).is_err());
    }

    #[test]
    fn the_release_key_is_read() {
        let signer = Signer::release().expect("key");
        assert!(!signer.has_signed(b"x", &sign(b"x")), "someone else's");
    }
}
