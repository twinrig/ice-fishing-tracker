package main

import (
	"bytes"
	"encoding/json"
	"image"
	"image/color"
	"image/png"
	"io"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestParseDirectTarget(t *testing.T) {
	kind, addr, err := parseDirectTarget("")
	if err != nil || kind != "usb" {
		t.Fatalf("empty: %s %s %v", kind, addr, err)
	}
	kind, addr, err = parseDirectTarget("usb")
	if err != nil || kind != "usb" {
		t.Fatalf("usb: %s %s %v", kind, addr, err)
	}
	kind, addr, err = parseDirectTarget("tcp://192.168.1.40:9100")
	if err != nil || kind != "tcp" || addr != "192.168.1.40:9100" {
		t.Fatalf("tcp url: %s %s %v", kind, addr, err)
	}
	kind, addr, err = parseDirectTarget("tcp://192.168.1.40")
	if err != nil || addr != "192.168.1.40:9100" {
		t.Fatalf("default port: %s %v", addr, err)
	}
	kind, addr, err = parseDirectTarget("10.0.0.8:9100")
	if err != nil || kind != "tcp" || addr != "10.0.0.8:9100" {
		t.Fatalf("bare host: %s %s %v", kind, addr, err)
	}
}

func solidPNG(width, height int) []byte {
	img := image.NewGray(image.Rect(0, 0, width, height))
	for y := 0; y < height; y++ {
		for x := 0; x < width; x++ {
			img.Set(x, y, color.Black)
		}
	}
	var buf bytes.Buffer
	if err := png.Encode(&buf, img); err != nil {
		panic(err)
	}
	return buf.Bytes()
}

func TestDirectPrintTCP9100(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	gotCh := make(chan []byte, 1)
	errCh := make(chan error, 1)
	go func() {
		deadline := time.Now().Add(5 * time.Second)
		for time.Now().Before(deadline) {
			_ = ln.(*net.TCPListener).SetDeadline(time.Now().Add(2 * time.Second))
			c, err := ln.Accept()
			if err != nil {
				if time.Now().After(deadline) {
					errCh <- err
					return
				}
				continue
			}
			_ = c.SetDeadline(time.Now().Add(2 * time.Second))
			b, err := io.ReadAll(c)
			c.Close()
			if err != nil {
				errCh <- err
				return
			}
			// /status probes the port with an empty connect; wait for the real job.
			if len(b) > 0 {
				gotCh <- b
				return
			}
		}
		errCh <- io.ErrUnexpectedEOF
	}()

	dir := t.TempDir()
	h := &handler{cfg: Config{
		Printer:      "Brother QL-1060N",
		Mode:         "direct",
		DirectTarget: "tcp://" + ln.Addr().String(),
		DirectModel:  "QL-1060N",
		LogFile:      filepath.Join(dir, "t.log"),
	}, exeDir: dir}
	mux := http.NewServeMux()
	mux.HandleFunc("/status", h.withCORS(h.status))
	mux.HandleFunc("/print", h.withCORS(h.print))
	srvLn, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer srvLn.Close()
	go http.Serve(srvLn, mux)

	// /status reports mode and target, and printer_found is true (listener is up).
	res, err := http.Get("http://" + srvLn.Addr().String() + "/status")
	if err != nil {
		t.Fatal(err)
	}
	var st map[string]any
	if err := json.NewDecoder(res.Body).Decode(&st); err != nil {
		t.Fatal(err)
	}
	res.Body.Close()
	if st["mode"] != "direct" || st["direct_model"] != "QL-1060N" {
		t.Fatalf("status %+v", st)
	}
	if st["printer_found"] != true {
		t.Fatalf("expected printer_found on live TCP target, got %+v", st)
	}
	if _, ok := st["direct_target"].(string); !ok {
		t.Fatalf("direct_target missing: %+v", st)
	}

	png := solidPNG(696, 2)
	req, _ := http.NewRequest(http.MethodPost, "http://"+srvLn.Addr().String()+"/print", bytes.NewReader(png))
	req.Header.Set("Origin", "http://127.0.0.1")
	req.Header.Set("Content-Type", "image/png")
	pres, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	body, _ := io.ReadAll(pres.Body)
	pres.Body.Close()
	if pres.StatusCode != http.StatusAccepted && pres.StatusCode != http.StatusOK {
		t.Fatalf("print status %d %s", pres.StatusCode, body)
	}

	var got []byte
	select {
	case got = <-gotCh:
	case err := <-errCh:
		t.Fatal(err)
	case <-time.After(3 * time.Second):
		t.Fatal("fake printer on port 9100-style TCP did not receive a job")
	}

	want, err := buildQLJob(ql1060n, [][]bool{solidPrintRow(), solidPrintRow()})
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, want) {
		t.Fatalf("TCP job (%d bytes) did not match golden QL-1060N raster (%d bytes)", len(got), len(want))
	}
}

func TestDirectRejectsPDFUnlessWindowsEngine(t *testing.T) {
	dir := t.TempDir()
	h := &handler{cfg: Config{Printer: "Brother QL-800", Mode: "direct", DirectModel: "QL-800", LogFile: filepath.Join(dir, "t.log")}, exeDir: dir}
	mux := http.NewServeMux()
	mux.HandleFunc("/print", h.withCORS(h.print))
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go http.Serve(ln, mux)
	req, _ := http.NewRequest(http.MethodPost, "http://"+ln.Addr().String()+"/print", bytes.NewReader([]byte("%PDF-1.4\n")))
	req.Header.Set("Origin", "http://127.0.0.1")
	req.Header.Set("Content-Type", "application/pdf")
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer res.Body.Close()
	if res.StatusCode != http.StatusBadRequest {
		t.Fatalf("direct+PDF should be 400, got %d", res.StatusCode)
	}
}

func TestLoadConfigDirectKeys(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "config.txt")
	if err := os.WriteFile(path, []byte(`
printer = Brother QL-800
paper = label
mode = direct
direct_target = usb
direct_model = QL-800
`), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg, err := loadConfig(path)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Mode != "direct" || cfg.DirectTarget != "usb" || cfg.DirectModel != "QL-800" || cfg.Paper != "label" {
		t.Fatalf("%+v", cfg)
	}
}
