#!/usr/bin/env python3
"""Copies the parts of the upstream engine that X-Ray.Pdf is made of, under our names.

    python3 tools/import-upstream.py <upstream checkout> <output directory>

The output has the layout of this folder (src/, tests/, licenses/) plus corpus/, which belongs in test_documents. Our copy
has changed since the import, so to take a newer upstream version, never write over it: run this for the commit README.md names
and for the new one, and apply the difference between the two outputs.
"""
import os
import re
import shutil
import sys

SOURCES = {
    "src/Broadside": "src/XRay.Pdf",
    "src/Broadside.Rendering": "src/XRay.Pdf/Rasterizer",
    "src/Broadside.Fonts.Standard14": "src/XRay.Pdf/Fonts/Standard14",
    "src/Broadside.Fonts.Cmaps": "src/XRay.Pdf/Fonts/Cmaps",
    "tests/Broadside.TestSupport": "tests/XRay.Pdf.TestSupport",
    "tests/Broadside.GoldenImages": "tests/XRay.Pdf.TestSupport/GoldenImages",
    "tests/Broadside.Tests": "tests/XRay.Pdf.Tests",
    "tests/Broadside.Rendering.Tests": "tests/XRay.Pdf.Rendering.Tests",
    "tests/Corpus": "corpus",
    "tests/Golden": "corpus/golden",
    "tests/Broadside.Fuzz/Seeds": "corpus/fuzz-findings",
}

# Not taken: project files; dependency injection, which would bring three packages along; tests of what is not taken, or that
# need a corpus or program upstream downloads (real-world files, veraPDF, a browser), or that check upstream's own repository.
LEFT_OUT = re.compile(r"""(^|/)(bin|obj)/|\.csproj$|PublicAPI\.|(^|/)AssemblyInfo\.cs$|CompatibilitySuppressions
    |BroadsideServiceCollectionExtensions""", re.X)
LEFT_OUT_TESTS = re.compile(r"""/Hosting/(?!Capturing)|VerifyConfiguration
    |RealWorld|VeraPdf|CorpusGate|ResvgSuite|SvgRenderDiff|TrustedList|EuLotl|eu-lotl|CorpusDctReference|XmpReaderOracle
    |DiagnosticCatalogTests|DiagnosticCatalogArchitecture|DiagnosticModelTests|FuzzTargetMap""", re.X)

LICENCES = {
    "LICENSE": "LICENSE",
    "src/Broadside/THIRD-PARTY-NOTICES.txt": "licenses/THIRD-PARTY-NOTICES.txt",
    "src/Broadside.Fonts.Standard14/THIRD-PARTY-NOTICES.txt": "licenses/THIRD-PARTY-NOTICES-fonts.txt",
    "src/Broadside.Fonts.Cmaps/THIRD-PARTY-NOTICES.txt": "licenses/THIRD-PARTY-NOTICES-cmaps.txt",
}

# Where upstream's packages put them, which is where the notices say they are.
LICENCE_FOLDERS = {"Afm": "adobe-core14-afm", "GlyphList": "adobe-glyph-list", "CMaps": "adobe-cmap-resources", "Dct": "ijg"}


# Findings of upstream's fuzzer in parts that are not taken.
LEFT_OUT_FINDINGS = re.compile(r"/(css|docx-document|docx-package|epub-container|html|hyphenation-[a-z]+|markdown|tsl-parse|rich-text)/")


def left_out(source, path):
    return (LEFT_OUT.search(path)
            or source.startswith("tests/") and LEFT_OUT_TESTS.search(path)
            or source.endswith("Seeds") and LEFT_OUT_FINDINGS.search(path)
            or path in ("/THIRD-PARTY-NOTICES.txt", "/LICENSE.txt"))


def rename_code(s):
    s = re.sub(r"(\bnamespace |\busing (?:static )?|\busing \w+ = |global::)Broadside\b", r"\1XRay.Pdf", s)
    s = re.sub(r"\bBroadside\.GoldenImages\b", "XRay.Pdf.TestSupport", s)
    s = re.sub(r"\bBroadside(?=\.[A-Z])", "XRay.Pdf", s)
    # Not "broadside-corpus", the phrase the keys of the encrypted corpus files are derived from.
    return re.sub(r'"broadside-(?!corpus)', '"xray-pdf-', s).replace('"BROADSIDE_', '"XRAY_PDF_')


def rename_prose(s):
    s = re.sub(r"\bBroadside\b", "X-Ray.Pdf", s)
    # Numbers of upstream's issue tracker mean nothing here.
    s = re.sub(r" ?\((?:see )?issues? #\d+(?:(?:,| and|, and) ?#\d+)*\)", "", s)
    s = re.sub(r" ?\(#D?\d+(?:, ?#D?\d+)*\)", "", s)
    return re.sub(r"\b([Ii])ssue(s?) #(\d+)", r"\1ssue\2 \3 upstream", s)


def convert(s, is_test):
    s = rename_code(s)
    if not is_test:
        return rename_prose(s)
    # Text in the tests has to stay what the corpus files say, so only comments change.
    return "\n".join(rename_prose(line) if line.lstrip().startswith("//") else line for line in s.split("\n"))


def snapshot_name(name):
    """Class.Method_parameter=value.verified.txt becomes Class.Method_value.txt."""
    if ".verified." not in name:
        return name
    return re.sub(r"_[a-zA-Z]+=", "_", name.replace(".verified.", "."))


def main():
    upstream, output = sys.argv[1:3]
    for source, target in SOURCES.items():
        root = os.path.join(upstream, source)
        for folder, _, files in os.walk(root):
            for name in files:
                path = os.path.join(folder, name)
                relative = os.path.relpath(path, root)
                if left_out(source, "/" + relative):
                    continue
                parts = relative.split(os.sep)
                if parts[0] == "licenses" or (source.startswith("src/") and re.match(r"(LICENSE|README|MustRead|AUTHORS)", name)):
                    into = os.path.join("licenses", *(parts[1:] if parts[0] == "licenses" else [LICENCE_FOLDERS[parts[-2]], name]))
                else:
                    into = os.path.join(target, *parts[:-1], snapshot_name(name))
                into = os.path.join(output, into)
                os.makedirs(os.path.dirname(into), exist_ok=True)
                if name.endswith(".cs"):
                    with open(path, encoding="utf-8-sig") as f:
                        text = convert(f.read(), source.startswith("tests/"))
                    with open(into, "w", encoding="utf-8", newline="\n") as f:
                        f.write(text)
                else:
                    shutil.copyfile(path, into)
    for source, target in LICENCES.items():
        os.makedirs(os.path.dirname(os.path.join(output, target)) or ".", exist_ok=True)
        shutil.copyfile(os.path.join(upstream, source), os.path.join(output, target))


if __name__ == "__main__":
    main()
