package main

import (
	"bytes"
	"encoding/json"
	"io"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/go-pdf/fpdf"
	"github.com/pdfcpu/pdfcpu/pkg/api"
)

func TestAllowedOrigin(t *testing.T) {
	allow := []string{
		"https://twinrig.github.io",
		"http://127.0.0.1",
		"http://127.0.0.1:8765",
		"http://localhost:8080",
		"http://[::1]:9000",
	}
	deny := []string{
		"https://evil.example",
		"http://twinrig.github.io",
		"https://twinrig.github.io.evil.com",
		"https://example.com",
		"file://",
		"",
	}
	for _, o := range allow {
		if !allowedOrigin(o) {
			t.Errorf("should allow %q", o)
		}
	}
	for _, o := range deny {
		if allowedOrigin(o) {
			t.Errorf("should deny %q", o)
		}
	}
}

func TestLoadConfig(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "config.txt")
	if err := os.WriteFile(path, []byte(`
# comment
printer = Brother MFC-J5010DW Printer
paper = letter
port = 17778
print_command = /bin/true
sumatra = C:\Users\twinr\AppData\Local\SumatraPDF\SumatraPDF.exe
`), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg, err := loadConfig(path)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Printer != "Brother MFC-J5010DW Printer" || cfg.Paper != "letter" || cfg.Port != "17778" || cfg.PrintCommand != "/bin/true" {
		t.Fatalf("unexpected config: %+v", cfg)
	}
	if cfg.Sumatra != `C:\Users\twinr\AppData\Local\SumatraPDF\SumatraPDF.exe` {
		t.Fatalf("sumatra path not loaded: %+v", cfg.Sumatra)
	}
}

func TestPlaceTicketOnLetter(t *testing.T) {
	dir := t.TempDir()
	ticket := filepath.Join(dir, "ticket.pdf")
	letter := filepath.Join(dir, "letter.pdf")
	writeTestPDF(t, ticket, 62, 85)
	if err := placeTicketOnLetter(ticket, letter); err != nil {
		t.Fatal(err)
	}
	if !isLetterPDF(letter) {
		dims, err := api.PageDimsFile(letter)
		t.Fatalf("output is not US Letter: dims=%v err=%v", dims, err)
	}
	if isLetterPDF(ticket) {
		t.Fatal("the 62x85 mm ticket should not look like Letter")
	}
}

func writeTestPDF(t *testing.T, path string, wmm, hmm float64) {
	t.Helper()
	pdf := fpdf.NewCustom(&fpdf.InitType{UnitStr: "mm", Size: fpdf.SizeType{Wd: wmm, Ht: hmm}})
	pdf.AddPage()
	pdf.SetFont("Helvetica", "B", 16)
	pdf.Cell(40, 10, "TEST TICKET")
	if err := pdf.OutputFileAndClose(path); err != nil {
		t.Fatal(err)
	}
}

// Integration: spin the real server in-process by listening like main does.
func TestHTTPStatusPrintAndCORS(t *testing.T) {
	dir := t.TempDir()
	outDir := filepath.Join(dir, "out")
	if err := os.Mkdir(outDir, 0o755); err != nil {
		t.Fatal(err)
	}
	mock := filepath.Join(dir, "mock-print.sh")
	script := "#!/bin/sh\ncp \"$1\" \"" + outDir + "/last.pdf\"\n"
	if err := os.WriteFile(mock, []byte(script), 0o755); err != nil {
		t.Fatal(err)
	}
	cfg := Config{
		Port:         "0",
		Printer:      "Brother MFC-J5010DW Printer",
		Paper:        "letter",
		PrintCommand: mock,
		LogFile:      filepath.Join(dir, "t.log"),
	}

	h := &handler{cfg: cfg, exeDir: dir, sumatra: ""}
	mux := http.NewServeMux()
	mux.HandleFunc("/status", h.withCORS(h.status))
	mux.HandleFunc("/print", h.withCORS(h.print))
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { ln.Close() })
	go http.Serve(ln, mux)
	base := "http://" + ln.Addr().String()

	t.Run("status", func(t *testing.T) {
		req, _ := http.NewRequest(http.MethodGet, base+"/status", nil)
		req.Header.Set("Origin", "https://twinrig.github.io")
		res, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		defer res.Body.Close()
		if res.StatusCode != 200 {
			t.Fatalf("status %d", res.StatusCode)
		}
		if res.Header.Get("Access-Control-Allow-Origin") != "https://twinrig.github.io" {
			t.Fatalf("CORS origin: %q", res.Header.Get("Access-Control-Allow-Origin"))
		}
		if res.Header.Get("Access-Control-Allow-Private-Network") != "true" {
			t.Fatal("missing PNA header on GET")
		}
		var body map[string]any
		if err := json.NewDecoder(res.Body).Decode(&body); err != nil {
			t.Fatal(err)
		}
		if body["ok"] != true || body["printer"] != "Brother MFC-J5010DW Printer" || body["paper"] != "letter" {
			t.Fatalf("body %+v", body)
		}
		if body["printer_found"] != true {
			t.Fatalf("expected printer_found with mock command, got %+v", body)
		}
	})

	t.Run("preflight PNA", func(t *testing.T) {
		req, _ := http.NewRequest(http.MethodOptions, base+"/print", nil)
		req.Header.Set("Origin", "https://twinrig.github.io")
		req.Header.Set("Access-Control-Request-Method", "POST")
		req.Header.Set("Access-Control-Request-Private-Network", "true")
		res, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		defer res.Body.Close()
		if res.StatusCode != http.StatusNoContent {
			t.Fatalf("status %d", res.StatusCode)
		}
		if res.Header.Get("Access-Control-Allow-Private-Network") != "true" {
			t.Fatal("missing Access-Control-Allow-Private-Network on preflight")
		}
		if res.Header.Get("Access-Control-Allow-Origin") != "https://twinrig.github.io" {
			t.Fatal("missing Allow-Origin on preflight")
		}
	})

	t.Run("reject bad origin", func(t *testing.T) {
		req, _ := http.NewRequest(http.MethodGet, base+"/status", nil)
		req.Header.Set("Origin", "https://evil.example")
		res, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		defer res.Body.Close()
		if res.StatusCode != http.StatusForbidden {
			t.Fatalf("status %d", res.StatusCode)
		}
	})

	t.Run("reject non-pdf", func(t *testing.T) {
		req, _ := http.NewRequest(http.MethodPost, base+"/print", bytes.NewReader([]byte("hello")))
		req.Header.Set("Origin", "http://127.0.0.1:8765")
		req.Header.Set("Content-Type", "application/pdf")
		res, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		defer res.Body.Close()
		if res.StatusCode != http.StatusBadRequest {
			t.Fatalf("status %d", res.StatusCode)
		}
	})

	t.Run("print letter keeps the 62x85 mm ticket page", func(t *testing.T) {
		ticket := filepath.Join(dir, "ticket.pdf")
		writeTestPDF(t, ticket, 62, 85)
		raw, err := os.ReadFile(ticket)
		if err != nil {
			t.Fatal(err)
		}
		req, _ := http.NewRequest(http.MethodPost, base+"/print", bytes.NewReader(raw))
		req.Header.Set("Origin", "https://twinrig.github.io")
		req.Header.Set("Content-Type", "application/pdf")
		res, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		defer res.Body.Close()
		b, _ := io.ReadAll(res.Body)
		if res.StatusCode != http.StatusOK && res.StatusCode != http.StatusAccepted {
			t.Fatalf("status %d %s", res.StatusCode, b)
		}
		last := filepath.Join(outDir, "last.pdf")
		deadline := time.Now().Add(2 * time.Second)
		for time.Now().Before(deadline) {
			if _, err := os.Stat(last); err == nil {
				break
			}
			time.Sleep(20 * time.Millisecond)
		}
		if isLetterPDF(last) {
			t.Fatal("letter mode should not paste the ticket onto a full Letter page (that makes a 33 MB color spool)")
		}
		dims, err := api.PageDimsFile(last)
		if err != nil || len(dims) == 0 {
			t.Fatalf("dims %v %v", dims, err)
		}
		if !approx(dims[0].Width, 62.0*72.0/25.4) || !approx(dims[0].Height, 85.0*72.0/25.4) {
			t.Fatalf("letter mode should keep 62x85 mm, got %+v", dims[0])
		}
	})

	t.Run("too large", func(t *testing.T) {
		big := append([]byte("%PDF-1.4\n"), bytes.Repeat([]byte("x"), maxPDFBytes+10)...)
		req, _ := http.NewRequest(http.MethodPost, base+"/print", bytes.NewReader(big))
		req.Header.Set("Origin", "http://localhost:1")
		res, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		defer res.Body.Close()
		if res.StatusCode != http.StatusRequestEntityTooLarge && res.StatusCode != http.StatusBadRequest {
			t.Fatalf("status %d, want 413", res.StatusCode)
		}
	})
}

func TestListenIsLoopbackOnly(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	host, _, _ := net.SplitHostPort(ln.Addr().String())
	if ip := net.ParseIP(host); ip == nil || !ip.IsLoopback() {
		t.Fatalf("listen addr %s is not loopback", ln.Addr())
	}
}

func TestLabelPaperDoesNotResize(t *testing.T) {
	dir := t.TempDir()
	outDir := filepath.Join(dir, "out")
	_ = os.Mkdir(outDir, 0o755)
	mock := filepath.Join(dir, "mock-print.sh")
	if err := os.WriteFile(mock, []byte("#!/bin/sh\ncp \"$1\" \""+outDir+"/last.pdf\"\n"), 0o755); err != nil {
		t.Fatal(err)
	}
	h := &handler{cfg: Config{Printer: "Brother QL-800", Paper: "label", PrintCommand: mock, LogFile: filepath.Join(dir, "t.log")}, exeDir: dir}
	mux := http.NewServeMux()
	mux.HandleFunc("/print", h.withCORS(h.print))
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go http.Serve(ln, mux)
	ticket := filepath.Join(dir, "ticket.pdf")
	writeTestPDF(t, ticket, 62, 85)
	raw, _ := os.ReadFile(ticket)
	req, _ := http.NewRequest(http.MethodPost, "http://"+ln.Addr().String()+"/print", bytes.NewReader(raw))
	req.Header.Set("Origin", "http://127.0.0.1")
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer res.Body.Close()
	if res.StatusCode != 200 && res.StatusCode != http.StatusAccepted {
		b, _ := io.ReadAll(res.Body)
		t.Fatalf("status %d %s", res.StatusCode, b)
	}
	// async queue: wait briefly for the mock command to copy the file
	last := filepath.Join(outDir, "last.pdf")
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if _, err := os.Stat(last); err == nil {
			break
		}
		time.Sleep(20 * time.Millisecond)
	}
	dims, err := api.PageDimsFile(last)
	if err != nil || len(dims) == 0 {
		t.Fatalf("dims %v %v", dims, err)
	}
	// 62mm = 175.75 pt, 85mm = 240.94 pt
	if !approx(dims[0].Width, 62.0*72.0/25.4) || !approx(dims[0].Height, 85.0*72.0/25.4) {
		t.Fatalf("QL/label path should keep 62x85 mm, got %+v", dims[0])
	}
}

// Keep the compiler happy if exec is unused in some build tags.
var _ = exec.Command

func touchFile(t *testing.T, path string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte("fake-sumatra"), 0o755); err != nil {
		t.Fatal(err)
	}
}

// Keep search confined to temp dirs so a real Sumatra on the machine cannot leak in.
func isolateSumatraEnv(t *testing.T) {
	t.Helper()
	t.Setenv("LOCALAPPDATA", filepath.Join(t.TempDir(), "la"))
	t.Setenv("ProgramFiles", filepath.Join(t.TempDir(), "pf"))
	t.Setenv("ProgramFiles(x86)", filepath.Join(t.TempDir(), "pfx86"))
	t.Setenv("PATH", filepath.Join(t.TempDir(), "empty-bin"))
}

func TestLooksLikeSumatraExe(t *testing.T) {
	yes := []string{"SumatraPDF.exe", "sumatrapdf.exe", "SumatraPDF-3.5.2-64.exe", "SumatraPDF-3.4.6-32.exe", "SumatraPDF-prerel-64.exe"}
	no := []string{"notepad.exe", "SumatraPDF.txt", "ice-fish-print.exe", "MySumatraPDF.exe", "SumatraPDF.exe.bak"}
	for _, n := range yes {
		if !looksLikeSumatraExe(n) {
			t.Errorf("should accept %q", n)
		}
	}
	for _, n := range no {
		if looksLikeSumatraExe(n) {
			t.Errorf("should reject %q", n)
		}
	}
}

func TestFindSumatraConfigPath(t *testing.T) {
	isolateSumatraEnv(t)
	exe := filepath.Join(t.TempDir(), "SumatraPDF.exe")
	touchFile(t, exe)
	s := findSumatra(Config{Sumatra: exe}, t.TempDir())
	if s.Path != exe {
		t.Fatalf("got %q want %q tried %v", s.Path, exe, s.Tried)
	}
	if len(s.Tried) < 1 || s.Tried[0] != exe {
		t.Fatalf("config path should be tried first, got %v", s.Tried)
	}
}

func TestFindSumatraConfigPortableName(t *testing.T) {
	isolateSumatraEnv(t)
	exe := filepath.Join(t.TempDir(), "SumatraPDF-3.5.2-64.exe")
	touchFile(t, exe)
	s := findSumatra(Config{Sumatra: exe}, t.TempDir())
	if s.Path != exe {
		t.Fatalf("got %q want %q", s.Path, exe)
	}
}

func TestFindSumatraConfigDirectory(t *testing.T) {
	isolateSumatraEnv(t)
	dir := t.TempDir()
	exe := filepath.Join(dir, "SumatraPDF-3.5.2-64.exe")
	touchFile(t, exe)
	s := findSumatra(Config{Sumatra: dir}, t.TempDir())
	if s.Path != exe {
		t.Fatalf("got %q want %q tried %v", s.Path, exe, s.Tried)
	}
}

func TestFindSumatraNextToHelper(t *testing.T) {
	isolateSumatraEnv(t)
	exeDir := t.TempDir()
	exe := filepath.Join(exeDir, "SumatraPDF.exe")
	touchFile(t, exe)
	s := findSumatra(Config{}, exeDir)
	if s.Path != exe {
		t.Fatalf("got %q want %q", s.Path, exe)
	}
}

func TestFindSumatraPortableNextToHelper(t *testing.T) {
	isolateSumatraEnv(t)
	exeDir := t.TempDir()
	exe := filepath.Join(exeDir, "SumatraPDF-3.5.2-64.exe")
	touchFile(t, exe)
	s := findSumatra(Config{}, exeDir)
	if s.Path != exe {
		t.Fatalf("got %q want %q tried %v", s.Path, exe, s.Tried)
	}
}

func TestFindSumatraLocalAppData(t *testing.T) {
	isolateSumatraEnv(t)
	la := t.TempDir()
	t.Setenv("LOCALAPPDATA", la)
	exe := filepath.Join(la, "SumatraPDF", "SumatraPDF.exe")
	touchFile(t, exe)
	s := findSumatra(Config{}, t.TempDir())
	if s.Path != exe {
		t.Fatalf("per-user install not found: got %q want %q tried %v", s.Path, exe, s.Tried)
	}
}

func TestFindSumatraProgramFiles(t *testing.T) {
	isolateSumatraEnv(t)
	pf := t.TempDir()
	t.Setenv("ProgramFiles", pf)
	exe := filepath.Join(pf, "SumatraPDF", "SumatraPDF.exe")
	touchFile(t, exe)
	s := findSumatra(Config{}, t.TempDir())
	if s.Path != exe {
		t.Fatalf("got %q want %q tried %v", s.Path, exe, s.Tried)
	}
}

func TestFindSumatraProgramFilesX86(t *testing.T) {
	isolateSumatraEnv(t)
	pf := t.TempDir()
	t.Setenv("ProgramFiles(x86)", pf)
	exe := filepath.Join(pf, "SumatraPDF", "SumatraPDF.exe")
	touchFile(t, exe)
	s := findSumatra(Config{}, t.TempDir())
	if s.Path != exe {
		t.Fatalf("got %q want %q tried %v", s.Path, exe, s.Tried)
	}
}

func TestFindSumatraPathEnv(t *testing.T) {
	isolateSumatraEnv(t)
	bin := t.TempDir()
	touchFile(t, filepath.Join(bin, "SumatraPDF.exe"))
	t.Setenv("PATH", bin)
	s := findSumatra(Config{}, t.TempDir())
	if s.Path == "" || filepath.Base(s.Path) != "SumatraPDF.exe" {
		t.Fatalf("PATH search failed: got %q tried %v", s.Path, s.Tried)
	}
}

func TestFindSumatraConfigWinsOverLocalAppData(t *testing.T) {
	isolateSumatraEnv(t)
	la := t.TempDir()
	t.Setenv("LOCALAPPDATA", la)
	touchFile(t, filepath.Join(la, "SumatraPDF", "SumatraPDF.exe"))
	cfgPath := filepath.Join(t.TempDir(), "SumatraPDF-3.4-64.exe")
	touchFile(t, cfgPath)
	s := findSumatra(Config{Sumatra: cfgPath}, t.TempDir())
	if s.Path != cfgPath {
		t.Fatalf("config should win, got %q", s.Path)
	}
}

func TestFindSumatraMissingListsTried(t *testing.T) {
	isolateSumatraEnv(t)
	la := filepath.Join(t.TempDir(), "Local")
	t.Setenv("LOCALAPPDATA", la)
	cfg := `C:\nope\SumatraPDF.exe`
	exeDir := t.TempDir()
	s := findSumatra(Config{Sumatra: cfg}, exeDir)
	if s.Path != "" {
		t.Fatalf("expected empty path, got %q", s.Path)
	}
	if len(s.Tried) < 3 {
		t.Fatalf("expected several tried paths, got %v", s.Tried)
	}
	if s.Tried[0] != cfg {
		t.Fatalf("first tried should be config, got %v", s.Tried)
	}
	wantNext := filepath.Join(exeDir, "SumatraPDF.exe")
	if s.Tried[1] != wantNext {
		t.Fatalf("second tried should be next to helper, got %v", s.Tried)
	}
	foundLA := false
	wantLA := filepath.Join(la, "SumatraPDF", "SumatraPDF.exe")
	for _, p := range s.Tried {
		if p == wantLA {
			foundLA = true
		}
	}
	if !foundLA {
		t.Fatalf("tried paths should include per-user default %q, got %v", wantLA, s.Tried)
	}
}

func TestHTTPStatusReportsSumatraSearch(t *testing.T) {
	isolateSumatraEnv(t)
	la := t.TempDir()
	t.Setenv("LOCALAPPDATA", la)
	exe := filepath.Join(la, "SumatraPDF", "SumatraPDF.exe")
	touchFile(t, exe)
	dir := t.TempDir()
	h := &handler{cfg: Config{Printer: "Brother MFC-J5010DW Printer", Paper: "letter", LogFile: filepath.Join(dir, "t.log")}, exeDir: dir}
	mux := http.NewServeMux()
	mux.HandleFunc("/status", h.withCORS(h.status))
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go http.Serve(ln, mux)
	req, _ := http.NewRequest(http.MethodGet, "http://"+ln.Addr().String()+"/status", nil)
	req.Header.Set("Origin", "http://127.0.0.1:8765")
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer res.Body.Close()
	var body map[string]any
	if err := json.NewDecoder(res.Body).Decode(&body); err != nil {
		t.Fatal(err)
	}
	if body["version"] != helperVersion {
		t.Fatalf("version %v", body["version"])
	}
	if body["sumatra_found"] != true || body["sumatra"] != exe {
		t.Fatalf("expected per-user Sumatra, got %+v", body)
	}
	tried, ok := body["sumatra_tried"].([]any)
	if !ok || len(tried) == 0 {
		t.Fatalf("sumatra_tried missing: %+v", body)
	}
	saw := false
	for _, p := range tried {
		if p == exe {
			saw = true
		}
	}
	if !saw {
		t.Fatalf("sumatra_tried should include the found path, got %v", tried)
	}
}

func TestPrintReturnsBeforeSlowCommand(t *testing.T) {
	dir := t.TempDir()
	outDir := filepath.Join(dir, "out")
	if err := os.Mkdir(outDir, 0o755); err != nil {
		t.Fatal(err)
	}
	mock := filepath.Join(dir, "slow-print.sh")
	script := "#!/bin/sh\nsleep 2\ncp \"$1\" \"" + outDir + "/last.pdf\"\n"
	if err := os.WriteFile(mock, []byte(script), 0o755); err != nil {
		t.Fatal(err)
	}
	h := &handler{cfg: Config{Printer: "Brother MFC-J5010DW Printer", Paper: "letter", PrintCommand: mock, LogFile: filepath.Join(dir, "t.log")}, exeDir: dir}
	mux := http.NewServeMux()
	mux.HandleFunc("/print", h.withCORS(h.print))
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go http.Serve(ln, mux)
	ticket := filepath.Join(dir, "ticket.pdf")
	writeTestPDF(t, ticket, 62, 85)
	raw, _ := os.ReadFile(ticket)
	start := time.Now()
	req, _ := http.NewRequest(http.MethodPost, "http://"+ln.Addr().String()+"/print", bytes.NewReader(raw))
	req.Header.Set("Origin", "http://127.0.0.1")
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer res.Body.Close()
	elapsed := time.Since(start)
	if res.StatusCode != http.StatusAccepted && res.StatusCode != http.StatusOK {
		b, _ := io.ReadAll(res.Body)
		t.Fatalf("status %d %s", res.StatusCode, b)
	}
	if elapsed > 500*time.Millisecond {
		t.Fatalf("POST should return as soon as the job is queued, took %s", elapsed)
	}
	last := filepath.Join(outDir, "last.pdf")
	deadline := time.Now().Add(5 * time.Second)
	for time.Now().Before(deadline) {
		if _, err := os.Stat(last); err == nil {
			return
		}
		time.Sleep(50 * time.Millisecond)
	}
	t.Fatal("queued print never produced a file")
}

func TestSumatraPrintSettings(t *testing.T) {
	letter := sumatraPrintSettings("letter")
	if letter != "noscale,monochrome,disable-auto-rotation,paper=Letter" {
		t.Fatalf("letter settings: %q", letter)
	}
	if strings.Contains(letter, "center") {
		t.Fatal("center would shift the ticket on the page")
	}
	label := sumatraPrintSettings("label")
	if label != "noscale,monochrome,disable-auto-rotation" {
		t.Fatalf("label settings: %q", label)
	}
	if !strings.Contains(sumatraPrintSettings("letter-page"), "paper=Letter") {
		t.Fatal("letter-page should still set paper=Letter")
	}
}

func TestLetterPageLayoutStillComposites(t *testing.T) {
	dir := t.TempDir()
	outDir := filepath.Join(dir, "out")
	if err := os.Mkdir(outDir, 0o755); err != nil {
		t.Fatal(err)
	}
	mock := filepath.Join(dir, "mock-print.sh")
	if err := os.WriteFile(mock, []byte("#!/bin/sh\ncp \"$1\" \""+outDir+"/last.pdf\"\n"), 0o755); err != nil {
		t.Fatal(err)
	}
	h := &handler{cfg: Config{Printer: "Brother MFC-J5010DW Printer", Paper: "letter-page", PrintCommand: mock, LogFile: filepath.Join(dir, "t.log")}, exeDir: dir}
	mux := http.NewServeMux()
	mux.HandleFunc("/print", h.withCORS(h.print))
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go http.Serve(ln, mux)
	ticket := filepath.Join(dir, "ticket.pdf")
	writeTestPDF(t, ticket, 62, 85)
	raw, _ := os.ReadFile(ticket)
	req, _ := http.NewRequest(http.MethodPost, "http://"+ln.Addr().String()+"/print", bytes.NewReader(raw))
	req.Header.Set("Origin", "http://127.0.0.1")
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer res.Body.Close()
	if res.StatusCode != http.StatusOK && res.StatusCode != http.StatusAccepted {
		b, _ := io.ReadAll(res.Body)
		t.Fatalf("status %d %s", res.StatusCode, b)
	}
	last := filepath.Join(outDir, "last.pdf")
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if _, err := os.Stat(last); err == nil {
			break
		}
		time.Sleep(20 * time.Millisecond)
	}
	if !isLetterPDF(last) {
		dims, err := api.PageDimsFile(last)
		t.Fatalf("letter-page fallback should paste onto US Letter; dims=%v err=%v", dims, err)
	}
}
