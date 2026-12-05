package main

import (
	"log"
	"os"

	"github.com/wailsapp/wails/v3/pkg/application"
)

const frontendURL = "http://127.0.0.1:5173"

func main() {
	// Keep the native bridge on the existing loopback Vite development endpoint.
	if err := os.Setenv("FRONTEND_DEVSERVER_URL", frontendURL); err != nil {
		log.Fatal(err)
	}
	app := application.New(application.Options{
		Name:        "Flow Pilot",
		Description: "Flow Pilot scientific workbench",
		Assets:      application.AssetOptions{Handler: application.AssetFileServerFS(os.DirFS("../dist"))},
	})
	app.Window.NewWithOptions(application.WebviewWindowOptions{
		Name: "main", Title: "Flow Pilot",
		Width: 1280, Height: 800, MinWidth: 1280, MinHeight: 800,
		StartState: application.WindowStateMaximised,
		Frameless:  true, URL: "/?host=wails",
		DevToolsEnabled: true,
		Windows:         application.WindowsWindow{DisableMenu: true, NonClientRegionSupport: true},
	})
	if err := app.Run(); err != nil {
		log.Fatal(err)
	}
}
