package main

import (
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"testing"
)

func TestParseLoopbackServerURL(t *testing.T) {
	t.Parallel()

	validCases := []struct {
		name string
		raw  string
		want string
	}{
		{name: "default empty", raw: "", want: defaultServerURL},
		{name: "whitespace empty", raw: "   ", want: defaultServerURL},
		{name: "localhost with trailing slash", raw: "http://localhost:5100/", want: "http://localhost:5100"},
		{name: "ipv6 loopback", raw: "http://[::1]:5100", want: "http://[::1]:5100"},
		{name: "https loopback", raw: "https://127.0.0.1:5443", want: "https://127.0.0.1:5443"},
	}

	for _, tc := range validCases {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()
			got, err := parseLoopbackServerURL(tc.raw)
			if err != nil {
				t.Fatalf("parseLoopbackServerURL(%q) returned unexpected error: %v", tc.raw, err)
			}
			if got.String() != tc.want {
				t.Fatalf("parseLoopbackServerURL(%q) = %q, want %q", tc.raw, got.String(), tc.want)
			}
		})
	}

	invalidCases := []string{
		"http://example.com:5100",
		"ws://127.0.0.1:5100",
		"http://user:pass@127.0.0.1:5100",
		"http://127.0.0.1:5100/api",
		"http://127.0.0.1:5100?a=1",
	}

	for _, raw := range invalidCases {
		t.Run("reject_"+raw, func(t *testing.T) {
			t.Parallel()
			if _, err := parseLoopbackServerURL(raw); err == nil {
				t.Fatalf("parseLoopbackServerURL(%q) expected error, got nil", raw)
			}
		})
	}
}

func TestDesktopMiddlewareProxiesServerRoutesAndRewritesHost(t *testing.T) {
	t.Parallel()

	type recordedRequest struct {
		method      string
		host        string
		requestURI  string
		contentType string
		body        string
	}
	var backendCalls []recordedRequest

	backend := httptest.NewServer(http.HandlerFunc(func(rw http.ResponseWriter, req *http.Request) {
		bodyBytes, err := io.ReadAll(req.Body)
		if err != nil {
			t.Fatalf("read backend body: %v", err)
		}
		backendCalls = append(backendCalls, recordedRequest{
			method:      req.Method,
			host:        req.Host,
			requestURI:  req.URL.RequestURI(),
			contentType: req.Header.Get("Content-Type"),
			body:        string(bodyBytes),
		})
		rw.Header().Set("Content-Type", "application/json")
		rw.WriteHeader(http.StatusOK)
		_, _ = rw.Write([]byte(`{"ok":true}`))
	}))
	defer backend.Close()

	serverURL, err := parseLoopbackServerURL(backend.URL)
	if err != nil {
		t.Fatalf("parse backend URL: %v", err)
	}
	expectedBackendHost := serverURL.Host

	var nextPaths []string
	handler := newDesktopMiddleware(serverURL)(http.HandlerFunc(func(rw http.ResponseWriter, req *http.Request) {
		nextPaths = append(nextPaths, req.URL.Path)
		rw.WriteHeader(http.StatusOK)
		_, _ = rw.Write([]byte("frontend:" + req.URL.Path))
	}))

	// Proxied GET /api/system/status with query string
	req1 := httptest.NewRequest(http.MethodGet, "http://wails.localhost:5173/api/system/status?instrumentId=inst-1", nil)
	req1.Host = "wails.localhost:5173"
	rec1 := httptest.NewRecorder()
	handler.ServeHTTP(rec1, req1)
	if rec1.Code != http.StatusOK || rec1.Body.String() != `{"ok":true}` {
		t.Fatalf("GET /api/system/status = (%d, %q)", rec1.Code, rec1.Body.String())
	}

	// Proxied POST /api/instruments with JSON body
	req2 := httptest.NewRequest(http.MethodPost, "http://wails.localhost:5173/api/instruments", strings.NewReader(`{"name":"L35"}`))
	req2.Host = "wails.localhost:5173"
	req2.Header.Set("Content-Type", "application/json")
	rec2 := httptest.NewRecorder()
	handler.ServeHTTP(rec2, req2)
	if rec2.Code != http.StatusOK || rec2.Body.String() != `{"ok":true}` {
		t.Fatalf("POST /api/instruments = (%d, %q)", rec2.Code, rec2.Body.String())
	}

	// Proxied GET /health/live
	req3 := httptest.NewRequest(http.MethodGet, "http://wails.localhost:5173/health/live", nil)
	req3.Host = "wails.localhost:5173"
	rec3 := httptest.NewRecorder()
	handler.ServeHTTP(rec3, req3)
	if rec3.Code != http.StatusOK {
		t.Fatalf("GET /health/live = %d", rec3.Code)
	}

	if len(backendCalls) != 3 {
		t.Fatalf("expected 3 backend calls, got %d", len(backendCalls))
	}
	if backendCalls[0].host != expectedBackendHost || backendCalls[0].requestURI != "/api/system/status?instrumentId=inst-1" {
		t.Fatalf("unexpected first proxied request: %+v (want host %q)", backendCalls[0], expectedBackendHost)
	}
	if backendCalls[1].method != http.MethodPost || backendCalls[1].body != `{"name":"L35"}` || backendCalls[1].contentType != "application/json" {
		t.Fatalf("unexpected second proxied request: %+v", backendCalls[1])
	}
	if backendCalls[2].requestURI != "/health/live" {
		t.Fatalf("unexpected third proxied request: %+v", backendCalls[2])
	}

	// Non-server paths must fall through to next handler
	for _, path := range []string{"/api-docs", "/healthy", "/wails/runtime.js", "/"} {
		req := httptest.NewRequest(http.MethodGet, "http://wails.localhost:5173"+path, nil)
		rec := httptest.NewRecorder()
		handler.ServeHTTP(rec, req)
		if rec.Code != http.StatusOK || rec.Body.String() != "frontend:"+path {
			t.Fatalf("path %q was not delegated cleanly: (%d, %q)", path, rec.Code, rec.Body.String())
		}
	}
	if len(nextPaths) != 4 {
		t.Fatalf("expected 4 fallthrough paths, got %v", nextPaths)
	}
}

func TestDesktopMiddlewareServesRuntimeConfig(t *testing.T) {
	t.Parallel()

	serverURL, err := url.Parse("http://127.0.0.1:5100")
	if err != nil {
		t.Fatal(err)
	}
	handler := newDesktopMiddleware(serverURL)(http.NotFoundHandler())

	req := httptest.NewRequest(http.MethodGet, "http://wails.localhost:5173"+desktopConfigPath, nil)
	rec := httptest.NewRecorder()
	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusOK {
		t.Fatalf("GET config status = %d, want 200", rec.Code)
	}
	if ct := rec.Header().Get("Content-Type"); !strings.Contains(ct, "application/json") {
		t.Fatalf("Content-Type = %q, want application/json", ct)
	}
	if cc := rec.Header().Get("Cache-Control"); cc != "no-store" {
		t.Fatalf("Cache-Control = %q, want no-store", cc)
	}

	var cfg desktopRuntimeConfig
	if err := json.Unmarshal(rec.Body.Bytes(), &cfg); err != nil {
		t.Fatalf("unmarshal config body: %v", err)
	}
	if cfg.ServerOrigin != "http://127.0.0.1:5100" {
		t.Fatalf("ServerOrigin = %q, want http://127.0.0.1:5100", cfg.ServerOrigin)
	}

	postReq := httptest.NewRequest(http.MethodPost, "http://wails.localhost:5173"+desktopConfigPath, nil)
	postRec := httptest.NewRecorder()
	handler.ServeHTTP(postRec, postReq)
	if postRec.Code != http.StatusMethodNotAllowed {
		t.Fatalf("POST config status = %d, want 405", postRec.Code)
	}
}

func TestDesktopMiddlewareReturnsBadGatewayWhenServerUnavailable(t *testing.T) {
	t.Parallel()

	closedBackend := httptest.NewServer(http.NewServeMux())
	closedURL, err := parseLoopbackServerURL(closedBackend.URL)
	if err != nil {
		t.Fatal(err)
	}
	closedBackend.Close()

	handler := newDesktopMiddleware(closedURL)(http.NotFoundHandler())
	req := httptest.NewRequest(http.MethodGet, "http://wails.localhost:5173/api/system/status", nil)
	rec := httptest.NewRecorder()
	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusBadGateway {
		t.Fatalf("status = %d, want 502", rec.Code)
	}
}
