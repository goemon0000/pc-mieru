"""Create package/copyright and source inventories from a Debian root."""
import re
import shutil
import subprocess
import sys
from pathlib import Path


def inventories(root, target, query):
    target.mkdir(parents=True, exist_ok=True)
    licenses = target / "copyright"
    licenses.mkdir()
    packages = ["package\tversion\tlicense declarations\tcopyright file"]
    sources = set()
    for line in query.splitlines():
        status, package, version, source, source_version, built_using, static_using = line.split("\t")
        if status != "installed":
            continue
        name = package.split(":")[0]
        copyright_file = root / "usr/share/doc" / name / "copyright"
        if not copyright_file.is_file():
            raise ValueError(f"Missing copyright for {package}")
        # Include the full copyright text, even for non-DEP-5 documents.
        dest = licenses / f"{package.replace(':', '_')}.txt"
        shutil.copyfile(copyright_file, dest)
        declarations = sorted(set(re.findall(r"^License:[ \t]*(\S[^\r\n]*)",
                                              dest.read_text(errors="replace"), re.M)))
        packages.append("\t".join((package, version, "; ".join(declarations) or "See full copyright",
                                   f"copyright/{dest.name}")))
        sources.add((source or name, source_version or version))
        for field in (built_using, static_using):
            if not field:
                continue
            for item in field.split(","):
                match = re.fullmatch(r"\s*([a-z0-9+.-]+)\s*\(=\s*([^\s)]+)\s*\)\s*", item)
                if not match:
                    raise ValueError(f"Unrecognized Built-Using in {package}")
                sources.add(match.groups())
    if len(packages) == 1:
        raise ValueError("Empty package inventory")
    (target / "packages.tsv").write_text("\n".join(packages) + "\n", encoding="utf-8")
    (target / "sources.tsv").write_text("source\tversion\n" + "".join(
        f"{source}\t{version}\n" for source, version in sorted(sources)), encoding="utf-8")


if __name__ == "__main__":
    query = subprocess.check_output([
        "dpkg-query", "-W", "-f=${db:Status-Status}\t${binary:Package}\t${Version}\t"
        "${source:Package}\t${source:Version}\t${Built-Using}\t${Static-Built-Using}\n"
    ], text=True, timeout=60)
    inventories(Path("/"), Path(sys.argv[1]), query)
