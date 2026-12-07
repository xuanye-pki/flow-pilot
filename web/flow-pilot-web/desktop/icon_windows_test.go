//go:build windows && amd64

package main

import (
	"syscall"
	"testing"
)

func TestEmbeddedWindowsIconResourceLoads(t *testing.T) {
	kernel32 := syscall.NewLazyDLL("kernel32.dll")
	user32 := syscall.NewLazyDLL("user32.dll")
	getModuleHandle := kernel32.NewProc("GetModuleHandleW")
	loadIcon := user32.NewProc("LoadIconW")

	hModule, _, err := getModuleHandle.Call(0)
	if hModule == 0 {
		t.Fatalf("GetModuleHandleW(nil) failed: %v", err)
	}

	// Resource ID 3 matches Wails v3's embedded Windows app icon lookup.
	hIcon, _, err := loadIcon.Call(hModule, uintptr(3))
	if hIcon == 0 {
		t.Fatalf("LoadIconW(hModule, 3) returned 0: %v", err)
	}
}
