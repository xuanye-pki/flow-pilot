"""Check the replay fixtures using the legacy Wine Color Analysis equations."""

import csv
import json
import math
from pathlib import Path


ROOT = Path(__file__).resolve().parent
COLOR_TOLERANCE = 1e-5


def read_spectrum(path, value_column):
    with path.open(encoding="utf-8", newline="") as stream:
        rows = list(csv.DictReader(stream))
    wavelengths = [int(row["wavelength_nm"]) for row in rows]
    assert len(set(wavelengths)) == len(rows), path
    return dict(zip(wavelengths, (float(row[value_column]) for row in rows), strict=True))


def calculate_color(absorbance, pathlength, illuminant, observers):
    scaled = {nm: value * 10 / pathlength for nm, value in absorbance.items()}
    a420, a520, a620 = (scaled[nm] for nm in (420, 520, 620))
    transmission = {nm: 100 * 10 ** -scaled[nm] for nm in illuminant}
    denominator = math.fsum(illuminant[nm] * observers[1][nm] for nm in illuminant)
    x, y, z = (
        math.fsum(transmission[nm] * illuminant[nm] * observer[nm] for nm in illuminant)
        / denominator
        for observer in observers
    )
    fx = (x / 94.811) ** (1 / 3)
    fy = (y / 100) ** (1 / 3)
    zn = z / 107.304
    fz = zn ** (1 / 3) if zn > 0.008856 else 7.787 * zn + 16 / 116
    return {
        "color_intensity": a420 + a520 + a620,
        "wine_hue": a420 / a520,
        "L_star": 116 * fy - 16,
        "a_star": 500 * (fx - fy),
        "b_star": 200 * (fy - fz),
    }


def main():
    manifest = json.loads((ROOT / "samples.json").read_text(encoding="utf-8"))
    illuminant = read_spectrum(ROOT / "references/Illuminant_D65.csv", "relative_power")
    observers = [
        read_spectrum(ROOT / f"references/{axis}_1964.csv", "matching_weight")
        for axis in "XYZ"
    ]
    reference_grid = list(range(780, 379, -5))
    for reference in (illuminant, *observers):
        assert list(reference) == reference_grid
        assert all(math.isfinite(value) and value >= 0 for value in reference.values())

    samples = manifest["samples"]
    assert len(samples) == len({sample["id"] for sample in samples}) == 5
    for sample in samples:
        spectrum = ROOT / sample["color_spectrum"]
        reconstructed = read_spectrum(spectrum, "absorbance_reconstructed")
        digitized = read_spectrum(spectrum, "absorbance_digitized")
        for curve in (reconstructed, digitized):
            assert list(curve) == list(range(780, 379, -1)), spectrum
            assert all(math.isfinite(value) and value >= 0 for value in curve.values())
        length = sample["pathlength_mm"]
        assert length == {"red": 2, "white": 10}[sample["wine_type"]], sample["id"]
        actual = calculate_color(reconstructed, length, illuminant, observers)
        assert actual.keys() == sample["expected_color_from_table_2"].keys()
        for key, expected in sample["expected_color_from_table_2"].items():
            assert math.isclose(actual[key], expected, rel_tol=0, abs_tol=COLOR_TOLERANCE), (
                sample["id"], key, actual[key], expected
            )
        polyphenols = sample["polyphenols"]
        assert polyphenols["wavelength_nm"] == 280
        corrected = (
            polyphenols["absorbance_reconstructed"]
            * 10
            / length
            * manifest["polyphenols_assumed_dilution_factor"]
        )
        assert math.isclose(
            corrected, polyphenols["corrected_absorbance_from_table_3"],
            rel_tol=0, abs_tol=1e-8,
        ), (sample["id"], corrected)
        print(f"{sample['name']}: {len(reconstructed)} scan points, color and A280 verified")


if __name__ == "__main__":
    main()
