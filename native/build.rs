use std::{env, fs, path::PathBuf, process::Command};
fn main() {
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let app = PathBuf::from("../src/CodexGuardian.App");
    for file in ["guardian.ico", "app.manifest"] {
        println!("cargo:rerun-if-changed={}", app.join(file).display());
        fs::copy(app.join(file), out.join(file)).unwrap();
    }
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-changed=Cargo.toml");
    let ver = env!("CARGO_PKG_VERSION");
    let numeric = ver.replace('.', ",");
    fs::write(
        out.join("desk.rc"),
        format!(
            r#"#pragma code_page(65001)
1 ICON "guardian.ico"
1 24 "app.manifest"
1 VERSIONINFO
FILEVERSION {numeric},0
PRODUCTVERSION {numeric},0
FILEOS 0x40004
FILETYPE 1
BEGIN
 BLOCK "StringFileInfo"
 BEGIN
  BLOCK "080404B0"
  BEGIN
   VALUE "FileDescription", "QuotaTempo\0"
   VALUE "FileVersion", "{ver}.0\0"
   VALUE "ProductName", "QuotaTempo\0"
   VALUE "ProductVersion", "{ver}\0"
   VALUE "OriginalFilename", "CodexQuotaDesk.exe\0"
  END
 END
 BLOCK "VarFileInfo"
 BEGIN
  VALUE "Translation", 0x804, 1200
 END
END
"#
        ),
    )
    .unwrap();
    assert!(Command::new("rc.exe")
        .current_dir(&out)
        .args(["/nologo", "desk.rc"])
        .status()
        .unwrap()
        .success());
    println!(
        "cargo:rustc-link-arg-bin=quota-desk={}",
        out.join("desk.res").display()
    );
    println!("cargo:rustc-link-arg-bin=quota-desk=/MANIFEST:NO");
    println!("cargo:rustc-link-arg-cdylib=/NOIMPLIB");
    println!("cargo:rustc-link-arg-cdylib=/NOEXP");
}
