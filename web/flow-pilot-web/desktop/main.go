package main

import (
	"context"
	_ "embed"
	"encoding/json"
	"fmt"
	"log"
	"net"
	"net/http"
	"net/http/httputil"
	"net/url"
	"os"
	"strings"
	"time"

	"github.com/wailsapp/wails/v3/pkg/application"
)

const (
	defaultFrontendURL = "http://127.0.0.1:5273"
	defaultServerURL   = "http://127.0.0.1:5100"
	serverURLEnv       = "FLOWPILOT_SERVER_URL"
	desktopConfigPath  = "/__flowpilot_desktop__/config.json"
)

//go:embed appicon.png
var appIcon []byte

type desktopRuntimeConfig struct {
	ServerOrigin string `json:"serverOrigin"`
}

func parseLoopbackServerURL(raw string) (*url.URL, error) {
	trimmed := strings.TrimSpace(raw)
	if trimmed == "" {
		trimmed = defaultServerURL
	}

	parsed, err := url.Parse(trimmed)
	if err != nil {
		return nil, fmt.Errorf("invalid %s: %w", serverURLEnv, err)
	}
	if parsed.Scheme != "http" && parsed.Scheme != "https" {
		return nil, fmt.Errorf("invalid %s scheme %q: must be http or https", serverURLEnv, parsed.Scheme)
	}
	if parsed.Host == "" || parsed.User != nil || parsed.RawQuery != "" || parsed.Fragment != "" {
		return nil, fmt.Errorf("invalid %s %q: must be a bare origin", serverURLEnv, raw)
	}
	if parsed.Path != "" && parsed.Path != "/" {
		return nil, fmt.Errorf("invalid %s %q: must not include a path", serverURLEnv, raw)
	}

	hostname := parsed.Hostname()
	ip := net.ParseIP(hostname)
	if !strings.EqualFold(hostname, "localhost") && (ip == nil || !ip.IsLoopback()) {
		return nil, fmt.Errorf("invalid %s host %q: must be a loopback address", serverURLEnv, hostname)
	}

	parsed.Path = ""
	parsed.RawPath = ""
	parsed.OmitHost = false
	return parsed, nil
}

func hasPathPrefix(path string, prefix string) bool {
	return path == prefix || strings.HasPrefix(path, prefix+"/")
}

func isServerProxyPath(path string) bool {
	return hasPathPrefix(path, "/api") || hasPathPrefix(path, "/health") || hasPathPrefix(path, "/hubs")
}

func newServerReverseProxy(serverURL *url.URL) *httputil.ReverseProxy {
	dialer := &net.Dialer{
		Timeout:   5 * time.Second,
		KeepAlive: 30 * time.Second,
	}
	targetHostname := serverURL.Hostname()

	return &httputil.ReverseProxy{
		Rewrite: func(pr *httputil.ProxyRequest) {
			pr.SetURL(serverURL)
		},
		Transport: &http.Transport{
			// Never send loopback server traffic through system or environment HTTP proxies.
			Proxy: nil,
			DialContext: func(ctx context.Context, network, addr string) (net.Conn, error) {
				if strings.EqualFold(targetHostname, "localhost") || targetHostname == "127.0.0.1" {
					return dialer.DialContext(ctx, "tcp4", addr)
				}
				return dialer.DialContext(ctx, network, addr)
			},
			MaxIdleConnsPerHost: 64,
			IdleConnTimeout:     90 * time.Second,
		},
		ErrorHandler: func(rw http.ResponseWriter, req *http.Request, err error) {
			log.Printf("[desktop] server proxy error (%s %s): %v", req.Method, req.URL.Path, err)
			http.Error(rw, "Flow Pilot Server is unreachable.", http.StatusBadGateway)
		},
	}
}

func newDesktopMiddleware(serverURL *url.URL) application.Middleware {
	payload, err := json.Marshal(desktopRuntimeConfig{ServerOrigin: serverURL.String()})
	if err != nil {
		log.Fatal(err)
	}
	proxy := newServerReverseProxy(serverURL)

	return func(next http.Handler) http.Handler {
		return http.HandlerFunc(func(rw http.ResponseWriter, req *http.Request) {
			if req.URL.Path == desktopConfigPath {
				if req.Method != http.MethodGet && req.Method != http.MethodHead {
					rw.Header().Set("Allow", "GET, HEAD")
					http.Error(rw, "Method Not Allowed", http.StatusMethodNotAllowed)
					return
				}
				rw.Header().Set("Content-Type", "application/json; charset=utf-8")
				rw.Header().Set("Cache-Control", "no-store")
				rw.WriteHeader(http.StatusOK)
				if req.Method == http.MethodGet {
					_, _ = rw.Write(payload)
				}
				return
			}

			if isServerProxyPath(req.URL.Path) {
				proxy.ServeHTTP(rw, req)
				return
			}

			next.ServeHTTP(rw, req)
		})
	}
}

func main() {
	// Keep the native bridge on the existing loopback Vite development endpoint unless overridden.
	if os.Getenv("FRONTEND_DEVSERVER_URL") == "" {
		if err := os.Setenv("FRONTEND_DEVSERVER_URL", defaultFrontendURL); err != nil {
			log.Fatal(err)
		}
	}

	serverURL, err := parseLoopbackServerURL(os.Getenv(serverURLEnv))
	if err != nil {
		log.Fatal(err)
	}

	app := application.New(application.Options{
		Name:        "Flow Pilot",
		Description: "Flow Pilot scientific workbench",
		Icon:        appIcon,
		Assets: application.AssetOptions{
			Handler:    application.AssetFileServerFS(os.DirFS("../dist")),
			Middleware: newDesktopMiddleware(serverURL),
		},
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
