# X-Ray.PS: open cases

What is left from comparing all 583 PS and EPS files of `test_documents` with Ghostscript 10.02.1 and with a
second interpreter that shares no code with it, PostForge 0.9.5. Paths are relative to `test_documents`.
"The PLRM" is the PostScript Language Reference, 3rd edition.

| Group | Files |
|---|---|
| All three agree | 315 |
| X-Ray and Ghostscript agree, PostForge differs | 146 |
| X-Ray and PostForge agree, Ghostscript differs | 25 |
| Ghostscript and PostForge agree, X-Ray differs | 5 |
| All three differ | 40 |
| PostForge gives no page, X-Ray and Ghostscript agree | 39 |
| PostForge gives no page, X-Ray and Ghostscript differ | 13 |

A group says how the pages compare at 72 dpi, not who is right. None of the cases below is a proven error of
X-Ray. The managed and Skia image writers were checked with small programs only, not on these files.

## Only X-Ray differs

### Lists of the installed fonts

`ps/functional/NINFIV14/FONTS1.PS`, `FONTS2.PS`, `FONTS3.PS` (same folder)

- Drawn: the names in our FontDirectory. The other two draw their own.
- Specification: which fonts a device has is its own business.
- Change: none needed.

### Arial

`ps/functional/TRNSFM04/FLIP1.PS`, `FLIP2.PS` (same folder)

- Drawn: Liberation Sans. The other two draw Nimbus Sans.
- Specification: `findfont` may substitute any font. Liberation Sans has the metrics of Arial.
- Change: none needed. The choice is made in `Fonts/FontResolver.cs`, `ResolveLiberationPath`.

## All three differ

### CMYK colors

`ps/integration/PAGEJAVA-73-5.eps`, `PAGEJAVA-271.eps`, `PAGENET-211-1.eps`, `PAGENET-229.eps`, `PAGENET-709.eps`,
`PDFNET-48209.eps`, `PDFNET-49989.eps`, `PDFNET-50145-2.eps`, `TestColorMap.eps` (same folder), `ps/xmp/TestColorMap.eps`

- Drawn: colors by the formula of the PLRM, section 7.2.4, brighter than ink. Ghostscript goes through an ICC
  profile. PostForge uses the formula with `--no-icc`, and its own gaps (below) make the third difference.
- The same difference alone puts these in the group where only Ghostscript differs:
  `ps/functional/COLOR13/CMYK1.PS`, `CMYK2.PS`, `OVRPRNT1.PS`, `OVRPRNT2.PS`, `SEPARATE.PS`, `TRAP1.PS`, `TRAP2.PS`,
  `ps/integration/PAGEJAVA-194.eps`, `PAGEJAVA-218.eps`, `PAGENET-213.eps`, `PAGENET-231.eps`, `PAGENET-361-6.eps`,
  `PAGENET-361-8.eps`, `PAGENET-361-12.eps`, `PDFNET-44228.ps`, `PDFNET-50145-4.eps`, `PDFNET-50145-5.eps`, and
  `ps/xmp/PAGENET-361-6.eps`, `PAGENET-361-8.eps`, `PAGENET-361-12.eps`.
- Specification: the formula is the one it gives, and it lets a device do better.
- Change: only if the owner wants the look of ink: an ICC conversion next to the formula in
  `PostScript/ColorOperators.cs`, `Imaging/ImageDecoding.cs` and `Pdf/PdfWriter.cs`. `XRay.Psd` has ICC code.

### Pages turned by `%%ViewingOrientation`

`ps/integration/PDFNET-51026.ps`, and `ps/integration/PAGENET-202.ps` (pages 2 to 6; PostForge gives no page)

- Drawn: landscape, text upright. Ghostscript and PostForge show the page as the program painted it, on its side.
- Specification: the comment (Document Structuring Conventions, not the PLRM) is advice to a viewer.
- Doubt: a page with neither text nor images is still turned clockwise, which can be the wrong way.
- Change: `PsConverter.ApplyViewingOrientation`; leave such a page as it is, or follow the other pages of the file.

### Fonts that are not there

`ps/functional/TEXT03/JOPLIN.PS`, `SERPENT.PS`, `BEETHOVN.PS` (same folder; no page from PostForge for the last),
`ps/functional/NINFIV14/FONTS6.PS`, `ps/integration/clip_text.ps`, `ps/integration/PAGEJAVA-271.eps`

- Drawn: a substitute of our choice. Each of the others takes another one. `FONTS6` lists the fonts and has one page
  with us, five in Ghostscript.
- Specification: substitution is up to the implementation.
- Change: another entry in the tables `Equivalents`, `SansSerif` and `Monospaced` of `Fonts/FontResolver.cs`.

### Values the specification leaves open

`ps/functional/CLIPPN08/BBOX4.PS`, `PLYBACK2.PS` (same folder), `ps/functional/LANG05/WEIRD.PS`,
`ps/functional/NINFIV14/MEMUSAGE.PS`, `ps/functional/TRNSFM04/CTM.PS`

- `BBOX4`: the box around the control points of `arcto`, whose number of curves is not specified. Ours is PostForge's.
- `PLYBACK2`: places one letter per segment of a flattened circle, so it shows how fine `flattenpath` is. Ours and
  PostForge's go round the circle with some letters missing, and then have a second, blank page. Ghostscript crowds
  the letters into a quarter and gives one page. Change, if a finer circle is wanted: `flattenpath` in
  `PostScript/GraphicsOperators.cs`.
- `WEIRD`: the order of a dictionary under `forall`. `MEMUSAGE`: `vmstatus`. `CTM`: the default matrix of the device.

### Jobs that run into an error

`ps/integration/PAGENET-671.ps`, `ps/integration/PDFNEWJAVA-34271.ps`, `ps/functional/NINFIV14/TRIANGLE.PS`,
`ps/integration/PAGEJAVA-31.ps` (PostForge gives no page for the last two)

- Drawn with `SuppressErrors`: what the rest of the program paints. `PAGENET-671` 7 pages (Ghostscript 1, blank;
  PostForge 7, with the form, because it opened the file beside it), `PDFNEWJAVA-34271` 26 pages (7 and 2),
  `TRIANGLE` its shape (blank and none), `PAGEJAVA-31`, which begins with a UTF-8 byte order mark, 3 pages (1 and none).
- Specification: section 3.11, an error nobody handles ends the job. Without `SuppressErrors` we throw.
- Change: none, this is what the option is for. Not looked at: whether all 26 pages of `PDFNEWJAVA-34271` are complete.

### Differences of the rasteriser at 72 dpi

`ps/integration/PAGENET-212.ps`, `PDFNET-44779-2.ps`, `PDFNET-59981-p4.ps`, `PDFNET-59981-p29.ps`, `PAGEJAVA-73-2.eps`,
`PAGEJAVA-73-3.eps`, `PAGEJAVA-95-21.ps`, `PAGEJAVA-303.ps`, `PAGEJAVA-66.eps`, `PAGEJAVA-67.eps`, `PAGENET-613.eps`,
`template.eps`, `PDFNET-50250.ps`, `fill.ps` (same folder), `ps/functional/IMAGES09/wired_06.eps`;
with no page from PostForge: `ps/integration/PAGENET-80-2.ps`, `PDFNET-54742.ps`, `hatch_brush.ps`, `PAGEJAVA-95-1.ps`,
`PAGENET-675.ps`

- Drawn: the same page, with thin lines, bitmap letters or image edges a pixel off. Ghostscript resamples the bar
  codes of `PAGEJAVA-73-2` and `PAGEJAVA-73-3`; `PAGENET-613` and `template` differ in the size of the page
  (the box of the EPS, rounded or not); `PDFNET-50250` runs into the time limit in PostForge.
- Checked at 300 dpi, page 1, with both PDF files drawn by Ghostscript: `PAGENET-212` and `PDFNET-44779-2` differ in
  0.1 percent of the pixels, `PDFNET-59981-p4` in 0.02, `PAGENET-80-2` in 0.7. Drawn by poppler it is 1.1 to 1.8
  percent. The others were looked at by eye only.
- Specification: nothing to say. Change: none known.

### PostForge draws it wrong, Ghostscript nearly as we do

`ps/functional/COLOR13/ROSETTES.PS`, `ps/integration/PDFNET-44097.eps`, `ps/integration/PDFNET-44364.eps`

- Drawn: the router of the two EPS files is right in ours and Ghostscript's, black in PostForge's. `ROSETTES` shows
  the halftone of the device, and no two devices have the same.
- Change: none known.

## The second renderer gave no result

X-Ray and Ghostscript differ in `ps/integration/PAGEJAVA-62.ps` and `PAGEJAVA-63.ps` (the size of the page only),
`ps/integration/PAGENET-361-9.eps` and `ps/xmp/PAGENET-361-9.eps` (CMYK, as above), and in those named above:
`TRIANGLE.PS`, `BEETHOVN.PS`, `PAGEJAVA-31.ps`, `PAGENET-202.ps`, `PAGENET-80-2.ps`, `PDFNET-54742.ps`, `hatch_brush.ps`,
`PAGEJAVA-95-1.ps`, `PAGENET-675.ps`.

X-Ray and Ghostscript agree in the other 39, so a mistake the two share would not show:

- `ps/functional/FONTS10/`: `DECK1.PS`, `DECK2.PS`, `DIAMOND.PS`, `EMPTY.PS`, `HEART.PS`, `SCRABBLE.PS`, `SPADE.PS`,
  `SPADE2.PS`, `SUITFONT.PS`, `SUPERFNT.PS`
- `ps/functional/IMAGES09/`: `FILTERS1.PS`, `PAGEJAVA-95-12-image.ps`, `TestImages.eps`
- `ps/functional/LANG05/BINDING2.PS`; `ps/functional/NINFIV14/`: `EPS3.PS`, `ERROR1.PS`, `ERROR2.PS`;
  `ps/functional/PTRNS11/`: `DUCK1.PS`, `DUCK2.PS`, `DUCK3.PS`
- `ps/integration/`: `PAGEJAVA-95-12.ps`, `PAGEJAVA-95-13-for-testing.ps`, `PAGEJAVA-95-14.ps`, `PAGEJAVA-95-16.ps`,
  `PAGEJAVA-95-2-for-testing.ps`, `PAGENET-219.eps`, `PAGENET-316.ps`, `PAGENET-361-5.eps`, `PDFNET-44892.ps`,
  `PDFNET-45817.ps`, `PDFNET-48413.ps`, `PDFNET-48600.ps`, `PDFNET-53394.PS`, `RGB_8Tiff.eps`, `glyph_brush.ps`,
  `image_transparent.ps`, `minimal.ps`, `texture_brush.ps`; `ps/xmp/PAGENET-361-5.eps`

## Only Ghostscript differs, other than in color

- `ps/functional/FONTS10/symbol.ps`: Ghostscript draws an apple at code 128, which the Symbol encoding of the PLRM
  does not have.
- `ps/functional/FONTS10/zapfdingbats.ps`, `ps/functional/NINFIV14/CHAR.PS`: the brackets at codes 128 to 141.
- `ps/functional/LANG05/KNOWN2.PS`: whether `statusdict` has `diskonline`, which depends on the device.
- `ps/integration/PDFNET-60332.ps`: the program says that it must not be distilled again and stops when it runs in
  Ghostscript's `pdfwrite`, which then adds a page with "undefined eexec". Drawn to a picture it has no such page.

The 146 files where only PostForge differs were judged by the kind of difference, not one by one.

## Not a rendering case

`HostileProgramTests.Decoded_streams_that_are_kept_share_the_memory_limit` fails now and then when the whole project
runs: 3 of 12 runs before this work, 4 of 7 now that there are more tests. It passes alone and with
`-- --parallel none`. `Guard.Charge` measures the heap of the process against a baseline that includes garbage of the
tests beside it. Best guess: run the test in a collection that is not parallel. A host that converts several files
at once meets the same weakness: the limit on what is kept can then come late (or early).

## What PostForge cannot do

Learned from small programs, so that its gaps are not taken for ours: uncolored patterns, type 3 image masks of
another resolution, type 4 color keys (nearly), `settransfer`, `Extend` on one side of a radial shading,
CIEBasedDEF and CIEBasedDEFG (it stops), dashes of length zero, `StartData` of a CID font, some JPEG data and some
data read from `currentfile`, `strokepath` of closed paths, image masks at times as black boxes. Its page is Letter
where a program names none, Ghostscript's references are A4. It opens files that a program names.
Xpost, the other candidate, stops on 244 of the 583 files and lacks patterns, shadings and image dictionaries.

## Repeating the comparison

Both tools are separate programs under their own licences (PostForge: AGPL). Keep them outside the repository, run them
as programs only, and copy nothing from them. The corpus is untrusted: run them without rights and with a time limit.

```sh
W=/tmp/ps-compare; mkdir -p $W; cd $W          # python3 (3.13 here) with venv, gs, poppler-utils, python3-numpy, python3-pil
git clone https://github.com/AndyCappDev/postforge && cd postforge && git checkout 6b9894fb
python3 -m venv venv && ./venv/bin/pip install -e . "Cython>=3,<4"
./venv/bin/python setup_cython.py build_ext --inplace
cd <x-ray-others> && dotnet build XRay.PS/tools/XRay.PS.Cli -c Release
```

Save the script as `compare.py` in `$W` (a folder every user can reach: as root, PostForge is run as nobody) and run it, for all files or for some:

```sh
python3 -I compare.py <test_documents> <x-ray-others>/XRay.PS/tools/XRay.PS.Cli/bin/Release/net11.0/psconvert
python3 -I compare.py <test_documents> <psconvert> ps/functional/TRNSFM04/FLIP1.PS
```

It prints a group and a path for each file, then the counts, and leaves the pages in `out/`. All files take about
an hour on four cores. The fonts installed matter: the reference had fonts-urw-base35.

```python
import collections, glob, os, re, subprocess, sys
import numpy as np
from concurrent.futures import ThreadPoolExecutor
from PIL import Image, ImageFilter

W = os.path.dirname(os.path.abspath(__file__))
CORPUS, PSCONVERT = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
PAGES = 12  # as many pages of a file as are compared


def run(command, cwd, seconds=240):
    try:
        subprocess.run(command, cwd=cwd, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=seconds)
    except subprocess.TimeoutExpired:
        pass


def pictures(paths):
    pages = []
    for path in sorted(paths, key=lambda p: (len(p), p))[:PAGES]:
        image = Image.open(path).convert("RGBA")
        page = Image.new("RGBA", image.size, "white")
        page.alpha_composite(image)
        pages.append(np.asarray(page.convert("RGB")))
    return pages


def of_pdf(pdf, folder, name):
    if not os.path.exists(pdf):
        return 0, []
    info = subprocess.run(["pdfinfo", pdf], capture_output=True, text=True, errors="replace").stdout
    count = next((int(line.split()[1]) for line in info.splitlines() if line.startswith("Pages:")), 0)
    run(["pdftoppm", "-r", "72", "-png", "-l", str(PAGES), pdf, f"{folder}/{name}"], folder)
    return count, pictures(glob.glob(f"{glob.escape(folder)}/{name}-*.png"))


def differs(a, b, any_size):
    # A pixel counts when it is not within 48 of what the other page has within two pixels of it. The second
    # figure is for areas: the mean of nine by nine pixels.
    if not any_size and (abs(a.shape[0] - b.shape[0]) > 2 or abs(a.shape[1] - b.shape[1]) > 2):
        return True
    near = abs(a.shape[0] - b.shape[0]) <= 2 and abs(a.shape[1] - b.shape[1]) <= 2
    pick = min if near else max
    h, w = pick(a.shape[0], b.shape[0]), pick(a.shape[1], b.shape[1])

    def fit(page):  # from the bottom left, where the origin is
        page = page[-h:, :w]
        full = np.full((h, w, 3), 255, np.uint8)
        full[h - page.shape[0]:, :page.shape[1]] = page
        return full

    def filtered(page, kind):
        return np.asarray(Image.fromarray(page).filter(kind)).astype(int)

    def missing(x, y):
        return ((x < filtered(y, ImageFilter.MinFilter(5)) - 48) | (x > filtered(y, ImageFilter.MaxFilter(5)) + 48)).any(2)

    a, b = fit(a), fit(b)
    blur = ImageFilter.BoxBlur(4)
    return (missing(a.astype(int), b) | missing(b.astype(int), a)).mean() >= 0.0015 or (abs(filtered(a, blur) - filtered(b, blur)).max(2) > 45).mean() >= 0.0015


def same(a, b, postforge):
    # PostForge stops at PAGES, and its default page is Letter where the others have A4.
    if min(a[0], PAGES) != min(b[0], PAGES) or (a[0] != b[0] and not postforge):
        return False
    return not any(differs(x, y, postforge and {x.shape[:2], y.shape[:2]} == {(842, 595), (792, 612)}) for x, y in zip(a[1], b[1]))


def group(name):
    source, folder = f"{CORPUS}/{name}", f"{W}/out/{name}"
    os.makedirs(folder, exist_ok=True)
    os.chmod(folder, 0o777)
    for old in glob.glob(glob.escape(folder) + "/*"):
        os.remove(old)
    run([PSCONVERT, "pdf", source, folder + "/xray.pdf", "--suppress-errors"], folder)
    options = ["-dEPSCrop"] if name.lower().endswith(".eps") else []
    if not re.search(rb"^%%(Page)?Orientation:\s*Landscape|^%%ViewingOrientation:", open(source, "rb").read(65536), re.M):
        options.append("-dAutoRotatePages=/None")  # else pdfwrite turns a page whose text runs sideways
    run(["gs", "-q", "-dSAFER", "-dBATCH", "-dNOPAUSE", "-sPAPERSIZE=a4", *options, "-sDEVICE=pdfwrite", "-sOutputFile=gs.pdf", source], folder)
    command = [W + "/postforge/venv/bin/python", "-m", "postforge", "-d", "png", "-r", "72", "--no-icc", "--pages", f"1-{PAGES}",
               "--output-dir", folder, "-o", "pf.png", source]
    if os.geteuid() == 0:
        command = ["setpriv", "--reuid=65534", "--regid=65534", "--clear-groups", "env", "HOME=/tmp"] + command
    run(command, folder)
    xray, ghostscript = of_pdf(folder + "/xray.pdf", folder, "xray"), of_pdf(folder + "/gs.pdf", folder, "gs")
    pages = pictures(glob.glob(glob.escape(folder) + "/pf*.png"))
    postforge = len(pages), pages
    with_gs, with_pf, others = same(xray, ghostscript, False), same(xray, postforge, True), same(ghostscript, postforge, True)
    if not pages and ghostscript[0]:
        return "no second result, " + ("X-Ray = Ghostscript" if with_gs else "X-Ray differs")
    if with_gs:
        return "all agree" if with_pf else "only PostForge differs"
    if with_pf:
        return "all agree" if others else "only Ghostscript differs"
    return "only X-Ray differs" if others else "all differ"


names = sys.argv[3:] or sorted(os.path.relpath(os.path.join(folder, name), CORPUS)
                               for folder, _, found in os.walk(CORPUS + "/ps") for name in found if name.lower().endswith((".ps", ".eps")))
counts = collections.Counter()
with ThreadPoolExecutor(3) as pool:
    for name, result in zip(names, pool.map(group, names)):
        counts[result] += 1
        print(f"{result}: {name}", flush=True)
for result, count in sorted(counts.items()):
    print(count, result)
```
