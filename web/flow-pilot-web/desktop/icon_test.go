package main

import (
	"bytes"
	"encoding/binary"
	"image/png"
	"os"
	"testing"
)

func TestEmbeddedAppIconIsValidSquarePNG(t *testing.T) {
	t.Parallel()

	cfg, err := png.DecodeConfig(bytes.NewReader(appIcon))
	if err != nil {
		t.Fatalf("png.DecodeConfig(appIcon) error = %v", err)
	}
	if cfg.Width != cfg.Height || cfg.Width < 96 {
		t.Fatalf("appIcon dimensions = %dx%d, want square >= 96x96", cfg.Width, cfg.Height)
	}
}

func TestDesktopIconFileIsValidMultiSizeICO(t *testing.T) {
	t.Parallel()

	data, err := os.ReadFile("appicon.ico")
	if err != nil {
		t.Fatalf("os.ReadFile(appicon.ico) error = %v", err)
	}
	if len(data) < 6 {
		t.Fatalf("appicon.ico length = %d, want >= 6", len(data))
	}
	if data[0] != 0 || data[1] != 0 || data[2] != 1 || data[3] != 0 {
		t.Fatalf("appicon.ico header = %v, want [0 0 1 0]", data[:4])
	}

	count := int(binary.LittleEndian.Uint16(data[4:6]))
	dirEnd := 6 + count*16
	if count == 0 || len(data) < dirEnd {
		t.Fatalf("appicon.ico invalid entry count %d for length %d", count, len(data))
	}

	sizes := make(map[int]bool, count)
	for i := range count {
		entry := data[6+i*16 : 6+(i+1)*16]
		w := int(entry[0])
		if w == 0 {
			w = 256
		}
		h := int(entry[1])
		if h == 0 {
			h = 256
		}
		if w != h {
			t.Fatalf("entry %d non-square: %dx%d", i, w, h)
		}
		sz := int(binary.LittleEndian.Uint32(entry[8:12]))
		off := int(binary.LittleEndian.Uint32(entry[12:16]))
		if sz <= 0 || off < dirEnd || off+sz > len(data) {
			t.Fatalf("entry %d out of bounds: offset=%d size=%d len=%d", i, off, sz, len(data))
		}
		sizes[w] = true
	}

	for _, required := range []int{16, 32, 48, 256} {
		if !sizes[required] {
			t.Fatalf("appicon.ico missing required size %d; present=%v", required, sizes)
		}
	}
}
