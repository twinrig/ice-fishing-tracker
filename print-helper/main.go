// Ice Fish Fest local print helper.
// Listens only on 127.0.0.1 and silently prints weigh-in ticket PDFs
// through SumatraPDF to a named Windows printer.
package main

import (
	"bytes"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"sort"
	"strings"
	"sync"
	"time"

	"github.com/go-pdf/fpdf"
	"github.com/pdfcpu/pdfcpu/pkg/api"
	"github.com/pdfcpu/pdfcpu/pkg/pdfcpu/types"
)

const (
	helperVersion  = "1.1.0"
	defaultPort    = "17777"
	defaultPrinter = "Brother MFC-J5010DW Printer"
	maxPDFBytes    = 2 << 20 // 2 MB
)

type Config struct {
	Port         string
	Printer      string
	Paper        string // "letter" (inkjet), "label" (QL via Sumatra), or "letter-page"
	Mode         string // "windows" (SumatraPDF, default) or "direct" (QL raster)
	DirectTarget string // "usb" (Windows RAW queue) or "tcp://192.168.x.x:9100"
	DirectModel  string // "QL-800" or "QL-1060N"; empty = infer from printer name
	Sumatra      string
	PrintCommand string // testing: command that receives the PDF path as its last argument
	LogFile      string
}

func defaultConfig() Config {
	return Config{
		Port:    defaultPort,
		Printer: defaultPrinter,
		Paper:   "letter",
		Mode:    "windows",
	}
}

func main() {
	cfgPath := flag.String("config", "", "path to config.txt (defaults to the folder that contains this program)")
	flag.Parse()

	exeDir, err := exeDir()
	if err != nil {
		log.Fatal(err)
	}
	if *cfgPath == "" {
		*cfgPath = filepath.Join(exeDir, "config.txt")
	}
	cfg, err := loadConfig(*cfgPath)
	if err != nil {
		log.Fatalf("config: %v", err)
	}
	if err := setupLog(cfg, exeDir); err != nil {
		log.Fatalf("log: %v", err)
	}

	found := findSumatra(cfg, exeDir)
	log.Printf("ice-fish-print %s starting on 127.0.0.1:%s printer=%q paper=%s mode=%s direct_target=%q sumatra=%q",
		helperVersion, cfg.Port, cfg.Printer, cfg.Paper, cfg.Mode, cfg.DirectTarget, found.Path)
	if found.Path == "" {
		log.Printf("SumatraPDF not found; tried: %s", strings.Join(found.Tried, " | "))
	}

	h := &handler{cfg: cfg, exeDir: exeDir, sumatra: found.Path, sumatraTried: found.Tried}
	mux := http.NewServeMux()
	mux.HandleFunc("/status", h.withCORS(h.status))
	mux.HandleFunc("/print", h.withCORS(h.print))
	mux.HandleFunc("/", h.withCORS(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/" {
			http.NotFound(w, r)
			return
		}
		h.status(w, r)
	}))

	addr := net.JoinHostPort("127.0.0.1", cfg.Port)
	ln, err := net.Listen("tcp", addr)
	if err != nil {
		log.Fatalf("cannot listen on %s (is the helper already running?): %v", addr, err)
	}
	log.Printf("listening on http://%s  (GET /status to check)", addr)
	srv := &http.Server{Handler: mux, ReadHeaderTimeout: 10 * time.Second, ReadTimeout: 30 * time.Second}
	if err := srv.Serve(ln); err != nil && err != http.ErrServerClosed {
		log.Fatal(err)
	}
}

func exeDir() (string, error) {
	p, err := os.Executable()
	if err != nil {
		return os.Getwd()
	}
	p, err = filepath.EvalSymlinks(p)
	if err != nil {
		return filepath.Dir(p), nil
	}
	return filepath.Dir(p), nil
}

func setupLog(cfg Config, exeDir string) error {
	path := cfg.LogFile
	if path == "" {
		path = filepath.Join(exeDir, "print-helper.log")
	}
	f, err := os.OpenFile(path, os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	log.SetOutput(io.MultiWriter(os.Stdout, f))
	log.SetFlags(log.Ldate | log.Ltime)
	return nil
}

func loadConfig(path string) (Config, error) {
	cfg := defaultConfig()
	data, err := os.ReadFile(path)
	if err != nil {
		if os.IsNotExist(err) {
			log.Printf("no config file at %s – using defaults (printer %q, paper %s)", path, cfg.Printer, cfg.Paper)
			return cfg, nil
		}
		return cfg, err
	}
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") || strings.HasPrefix(line, ";") {
			continue
		}
		k, v, ok := strings.Cut(line, "=")
		if !ok {
			continue
		}
		k = strings.ToLower(strings.TrimSpace(k))
		v = strings.Trim(strings.TrimSpace(v), `"'`)
		switch k {
		case "port":
			if v != "" {
				cfg.Port = v
			}
		case "printer":
			if v != "" {
				cfg.Printer = v
			}
		case "paper":
			v = strings.ToLower(v)
			if v == "letter" || v == "label" || v == "letter-page" {
				cfg.Paper = v
			}
		case "sumatra", "sumatrapdf":
			cfg.Sumatra = v
		case "print_command", "print-command":
			cfg.PrintCommand = v
		case "mode":
			v = strings.ToLower(v)
			if v == "direct" || v == "windows" || v == "sumatra" {
				if v == "sumatra" {
					v = "windows"
				}
				cfg.Mode = v
			}
		case "direct_target", "direct-target", "directtarget":
			cfg.DirectTarget = v
		case "direct_model", "direct-model", "directmodel", "ql_model", "ql-model":
			cfg.DirectModel = v
		case "log", "log_file", "logfile":
			cfg.LogFile = v
		}
	}
	return cfg, nil
}

type sumatraSearch struct {
	Path  string
	Tried []string
}

func looksLikeSumatraExe(name string) bool {
	n := strings.ToLower(name)
	return n == "sumatrapdf.exe" || (strings.HasPrefix(n, "sumatrapdf-") && strings.HasSuffix(n, ".exe"))
}

// portableSumatraInDir lists SumatraPDF.exe and portable names like SumatraPDF-3.5.2-64.exe.
// Exact SumatraPDF.exe comes first, then names containing -64, then the rest, each group sorted.
func portableSumatraInDir(dir string) []string {
	ents, err := os.ReadDir(dir)
	if err != nil {
		return nil
	}
	var exact, amd64, other []string
	for _, e := range ents {
		if e.IsDir() || !looksLikeSumatraExe(e.Name()) {
			continue
		}
		p := filepath.Join(dir, e.Name())
		n := strings.ToLower(e.Name())
		switch {
		case n == "sumatrapdf.exe":
			exact = append(exact, p)
		case strings.Contains(n, "-64"):
			amd64 = append(amd64, p)
		default:
			other = append(other, p)
		}
	}
	sort.Strings(amd64)
	sort.Strings(other)
	out := append([]string{}, exact...)
	out = append(out, amd64...)
	return append(out, other...)
}

func alreadyTried(tried []string, p string) bool {
	for _, t := range tried {
		if strings.EqualFold(t, p) {
			return true
		}
	}
	return false
}

func findSumatra(cfg Config, exeDir string) sumatraSearch {
	var tried []string
	try := func(p string) bool {
		p = strings.TrimSpace(p)
		if p == "" || alreadyTried(tried, p) {
			return false
		}
		tried = append(tried, p)
		st, err := os.Stat(p)
		return err == nil && !st.IsDir()
	}
	result := func(p string) sumatraSearch {
		return sumatraSearch{Path: p, Tried: append([]string(nil), tried...)}
	}

	// 1. config.txt sumatra = path (file, or a folder containing a Sumatra exe / portable build)
	if cfg.Sumatra != "" {
		if try(cfg.Sumatra) {
			return result(cfg.Sumatra)
		}
		if st, err := os.Stat(cfg.Sumatra); err == nil && st.IsDir() {
			for _, p := range portableSumatraInDir(cfg.Sumatra) {
				if try(p) {
					return result(p)
				}
			}
		}
	}

	// 2. SumatraPDF.exe next to the helper, then portable names like SumatraPDF-3.x-64.exe
	if exeDir != "" {
		p := filepath.Join(exeDir, "SumatraPDF.exe")
		if try(p) {
			return result(p)
		}
		for _, p := range portableSumatraInDir(exeDir) {
			if try(p) {
				return result(p)
			}
		}
	}

	// 3. Per-user default install
	if la := os.Getenv("LOCALAPPDATA"); la != "" {
		p := filepath.Join(la, "SumatraPDF", "SumatraPDF.exe")
		if try(p) {
			return result(p)
		}
	}

	// 4. Machine-wide Program Files (env, then well-known Windows paths)
	for _, env := range []string{"ProgramFiles", "ProgramFiles(x86)"} {
		if root := os.Getenv(env); root != "" {
			p := filepath.Join(root, "SumatraPDF", "SumatraPDF.exe")
			if try(p) {
				return result(p)
			}
		}
	}
	if runtime.GOOS == "windows" {
		for _, p := range []string{
			`C:\Program Files\SumatraPDF\SumatraPDF.exe`,
			`C:\Program Files (x86)\SumatraPDF\SumatraPDF.exe`,
		} {
			if try(p) {
				return result(p)
			}
		}
	}

	// 5. App Paths and 6. uninstall InstallLocation (Windows registry)
	for _, p := range registrySumatraCandidates() {
		if try(p) {
			return result(p)
		}
	}

	// 7. PATH
	for _, name := range []string{"SumatraPDF.exe", "SumatraPDF"} {
		if p, err := exec.LookPath(name); err == nil {
			if try(p) {
				return result(p)
			}
		}
	}

	return sumatraSearch{Tried: tried}
}

type printJob struct {
	path       string
	nBytes     int
	alsoRemove string
	direct     []byte // raw Brother QL raster job; if set, path is unused
}

type handler struct {
	cfg          Config
	exeDir       string
	sumatra      string
	sumatraTried []string
	mu           sync.Mutex
	jobs         chan printJob
	workerOnce   sync.Once
}

func (h *handler) ensurePrintWorker() {
	h.workerOnce.Do(func() {
		h.jobs = make(chan printJob, 32)
		go h.printWorker()
	})
}

func (h *handler) printWorker() {
	for job := range h.jobs {
		var err error
		if len(job.direct) > 0 {
			err = h.sendDirect(job.direct)
			if err != nil {
				log.Printf("direct print failed (%d bytes): %v", job.nBytes, err)
			} else {
				log.Printf("direct-printed %d bytes to %s", job.nBytes, h.directDest())
			}
		} else {
			err = h.runPrint(job.path)
			if err != nil {
				log.Printf("print failed (%d bytes): %v", job.nBytes, err)
			} else {
				log.Printf("printed %d bytes to %q paper=%s", job.nBytes, h.cfg.Printer, h.cfg.Paper)
			}
		}
		if job.path != "" {
			os.Remove(job.path)
		}
		if job.alsoRemove != "" && job.alsoRemove != job.path {
			os.Remove(job.alsoRemove)
		}
	}
}

func (h *handler) directDest() string {
	kind, addr, err := parseDirectTarget(h.cfg.DirectTarget)
	if err != nil {
		return h.cfg.DirectTarget
	}
	if kind == "tcp" {
		return "tcp://" + addr
	}
	return "usb/queue:" + h.cfg.Printer
}

func (h *handler) printMode() string {
	if strings.EqualFold(h.cfg.Mode, "direct") {
		return "direct"
	}
	return "windows"
}

func (h *handler) withCORS(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		origin := r.Header.Get("Origin")
		if origin != "" && !allowedOrigin(origin) {
			log.Printf("rejected origin %q from %s %s", origin, r.RemoteAddr, r.URL.Path)
			w.WriteHeader(http.StatusForbidden)
			fmt.Fprint(w, `{"ok":false,"error":"origin not allowed"}`)
			return
		}
		if origin != "" && allowedOrigin(origin) {
			w.Header().Set("Access-Control-Allow-Origin", origin)
			w.Header().Set("Vary", "Origin")
		}
		w.Header().Set("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
		w.Header().Set("Access-Control-Allow-Headers", "Content-Type")
		w.Header().Set("Access-Control-Allow-Private-Network", "true")
		w.Header().Set("Access-Control-Max-Age", "86400")
		if r.Method == http.MethodOptions {
			w.WriteHeader(http.StatusNoContent)
			return
		}
		next(w, r)
	}
}

func allowedOrigin(o string) bool {
	u, err := url.Parse(o)
	if err != nil || u.Host == "" {
		return false
	}
	if u.Scheme == "https" && u.Host == "twinrig.github.io" {
		return true
	}
	if u.Scheme == "http" {
		host := u.Hostname()
		if host == "127.0.0.1" || host == "localhost" || host == "::1" {
			return true
		}
	}
	return false
}

func (h *handler) status(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		http.Error(w, "method not allowed", http.StatusMethodNotAllowed)
		return
	}
	found, err := h.printerExists()
	if err != nil {
		log.Printf("printer check: %v", err)
	}
	s := findSumatra(h.cfg, h.exeDir)
	h.mu.Lock()
	h.sumatra = s.Path
	h.sumatraTried = s.Tried
	h.mu.Unlock()
	mode := h.printMode()
	target := "usb"
	if kind, addr, err := parseDirectTarget(h.cfg.DirectTarget); err == nil {
		if kind == "tcp" {
			target = "tcp://" + addr
		}
	} else if strings.TrimSpace(h.cfg.DirectTarget) != "" {
		target = h.cfg.DirectTarget
	}
	modelName := ""
	if m, err := h.resolveDirectModel(); err == nil {
		modelName = m.Name
	}
	w.Header().Set("Content-Type", "application/json")
	_ = json.NewEncoder(w).Encode(map[string]any{
		"ok":            true,
		"version":       helperVersion,
		"printer":       h.cfg.Printer,
		"printer_found": found,
		"paper":         h.cfg.Paper,
		"mode":          mode,
		"direct_target": target,
		"direct_model":  modelName,
		"sumatra":       s.Path,
		"sumatra_found": h.cfg.PrintCommand != "" || s.Path != "",
		"sumatra_tried": s.Tried,
	})
}

func (h *handler) handleDirectPrint(w http.ResponseWriter, body []byte) {
	if !pngMagic(body) {
		httpJSON(w, http.StatusBadRequest, "direct mode expects a PNG of the 62x85 mm ticket at 300 dpi. To use SumatraPDF instead, POST a PDF with ?engine=windows")
		return
	}
	model, err := h.resolveDirectModel()
	if err != nil {
		httpJSON(w, http.StatusBadRequest, err.Error())
		return
	}
	raster, err := rasterFromPNG(model, body)
	if err != nil {
		httpJSON(w, http.StatusBadRequest, err.Error())
		return
	}
	h.ensurePrintWorker()
	job := printJob{direct: raster, nBytes: len(raster)}
	select {
	case h.jobs <- job:
		httpJSON(w, http.StatusAccepted, "")
	case <-time.After(3 * time.Second):
		httpJSON(w, http.StatusServiceUnavailable, "print queue is busy")
	}
}

func (h *handler) print(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "method not allowed", http.StatusMethodNotAllowed)
		return
	}
	r.Body = http.MaxBytesReader(w, r.Body, maxPDFBytes)
	body, err := io.ReadAll(r.Body)
	if err != nil {
		httpJSON(w, http.StatusRequestEntityTooLarge, "file too large (max 2 MB)")
		return
	}
	forceWindows := r.URL.Query().Get("engine") == "windows"
	if !forceWindows && h.printMode() == "direct" {
		h.handleDirectPrint(w, body)
		return
	}
	if !bytes.HasPrefix(body, []byte("%PDF")) {
		httpJSON(w, http.StatusBadRequest, "body must be a PDF")
		return
	}

	s := findSumatra(h.cfg, h.exeDir)
	h.mu.Lock()
	h.sumatra = s.Path
	h.sumatraTried = s.Tried
	h.mu.Unlock()

	src, err := os.CreateTemp("", "ice-fish-ticket-*.pdf")
	if err != nil {
		httpJSON(w, http.StatusInternalServerError, "could not write temp file")
		return
	}
	src.Close()
	if err := os.WriteFile(src.Name(), body, 0o600); err != nil {
		os.Remove(src.Name())
		httpJSON(w, http.StatusInternalServerError, "could not write temp file")
		return
	}

	printPath := src.Name()
	alsoRemove := ""
	// Default letter mode keeps the 62x85 mm ticket page so Sumatra only
	// rasterizes the ticket (a full Letter bitmap at 300 DPI CMYK is ~33 MB
	// and can take minutes on a network inkjet). "letter-page" is the old
	// composite, kept as a fallback if a driver will not place a small page
	// at the top-left of Letter stock.
	if h.cfg.Paper == "letter-page" && !isLetterPDF(src.Name()) {
		out, err := os.CreateTemp("", "ice-fish-letter-*.pdf")
		if err != nil {
			os.Remove(src.Name())
			httpJSON(w, http.StatusInternalServerError, "could not write letter page")
			return
		}
		out.Close()
		if err := placeTicketOnLetter(src.Name(), out.Name()); err != nil {
			log.Printf("letter layout: %v", err)
			os.Remove(src.Name())
			os.Remove(out.Name())
			httpJSON(w, http.StatusInternalServerError, "could not place the ticket on letter paper")
			return
		}
		printPath = out.Name()
		alsoRemove = src.Name()
	}

	// Queue the (possibly slow) Sumatra/print_command work and return immediately so the
	// website does not time out and fall back to window.print after the job is already spooled.
	h.ensurePrintWorker()
	job := printJob{path: printPath, nBytes: len(body), alsoRemove: alsoRemove}
	select {
	case h.jobs <- job:
		httpJSON(w, http.StatusAccepted, "")
	case <-time.After(3 * time.Second):
		os.Remove(printPath)
		if alsoRemove != "" {
			os.Remove(alsoRemove)
		}
		httpJSON(w, http.StatusServiceUnavailable, "print queue is busy")
	}
}

func httpJSON(w http.ResponseWriter, code int, errMsg string) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(code)
	if errMsg == "" {
		fmt.Fprint(w, `{"ok":true}`)
		return
	}
	_ = json.NewEncoder(w).Encode(map[string]any{"ok": false, "error": errMsg})
}

func isLetterPDF(path string) bool {
	dims, err := api.PageDimsFile(path)
	if err != nil || len(dims) == 0 {
		return false
	}
	w, h := dims[0].Width, dims[0].Height
	// US Letter is 612 x 792 pt; allow a little tolerance and landscape swap.
	return (approx(w, 612) && approx(h, 792)) || (approx(w, 792) && approx(h, 612))
}

func approx(a, b float64) bool {
	if a > b {
		return a-b < 6
	}
	return b-a < 6
}

// placeTicketOnLetter pastes a 62x85 mm (or any smaller) ticket at the top-left
// of a US Letter page at 100% size, with no rotation.
func placeTicketOnLetter(ticketPath, outPath string) error {
	letter, err := os.CreateTemp("", "ice-fish-blank-letter-*.pdf")
	if err != nil {
		return err
	}
	letter.Close()
	defer os.Remove(letter.Name())

	pdf := fpdf.New("P", "pt", "Letter", "")
	pdf.AddPage()
	if err := pdf.OutputFileAndClose(letter.Name()); err != nil {
		return err
	}

	// pos:tl, scale 1 abs = original size, rot 0. off 0 0 is the page corner.
	wm, err := api.PDFWatermark(ticketPath, "rot:0, scale:1 abs, pos:tl, off:0 0", true, false, types.POINTS)
	if err != nil {
		return err
	}
	return api.AddWatermarksFile(letter.Name(), outPath, nil, wm, nil)
}

// sumatraPrintSettings asks Sumatra to print the ticket at 100% size, not
// centered, and in black-and-white. The page itself stays 62x85 mm so the
// "print as image" bitmap covers only the ticket, not a full Letter sheet.
// paper=Letter tells the printer the stock is Letter; omitting "center"
// leaves the small page at the top-left (Sumatra's "center" option is only
// a horizontal shift).
func sumatraPrintSettings(paper string) string {
	parts := []string{"noscale", "monochrome", "disable-auto-rotation"}
	if paper == "letter" || paper == "letter-page" {
		parts = append(parts, "paper=Letter")
	}
	return strings.Join(parts, ",")
}

func (h *handler) runPrint(pdfPath string) error {
	if h.cfg.PrintCommand != "" {
		cmd := exec.Command(h.cfg.PrintCommand, pdfPath)
		cmd.Stdout = os.Stdout
		cmd.Stderr = os.Stderr
		return runWithTimeout(cmd, 60*time.Second)
	}
	if runtime.GOOS != "windows" {
		return fmt.Errorf("no print_command configured (SumatraPDF is Windows-only)")
	}
	if h.sumatra == "" {
		return fmt.Errorf("SumatraPDF not found. Install it from https://www.sumatrapdfreader.org/ and set the path in config.txt")
	}
	settings := sumatraPrintSettings(h.cfg.Paper)
	cmd := exec.Command(h.sumatra, "-print-to", h.cfg.Printer, "-silent", "-print-settings", settings, pdfPath)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	return runWithTimeout(cmd, 60*time.Second)
}

func runWithTimeout(cmd *exec.Cmd, d time.Duration) error {
	if err := cmd.Start(); err != nil {
		return err
	}
	done := make(chan error, 1)
	go func() { done <- cmd.Wait() }()
	select {
	case err := <-done:
		return err
	case <-time.After(d):
		_ = cmd.Process.Kill()
		return fmt.Errorf("print timed out after %s", d)
	}
}

func (h *handler) printerExists() (bool, error) {
	if h.printMode() == "direct" {
		kind, addr, err := parseDirectTarget(h.cfg.DirectTarget)
		if err == nil && kind == "tcp" {
			return probeDirectTCP(addr), nil
		}
	}
	if h.cfg.PrintCommand != "" {
		if v := os.Getenv("ICE_FISH_MOCK_PRINTER_MISSING"); v == "1" || strings.EqualFold(v, "true") {
			return false, nil
		}
		return true, nil
	}
	if runtime.GOOS != "windows" {
		return false, nil
	}
	// List printer names and compare, ignoring case and extra spaces.
	cmd := exec.Command("powershell", "-NoProfile", "-Command",
		"Get-Printer | ForEach-Object { $_.Name }")
	out, err := cmd.Output()
	if err != nil {
		return false, err
	}
	want := normalizeName(h.cfg.Printer)
	for _, line := range strings.Split(string(out), "\n") {
		if normalizeName(line) == want && want != "" {
			return true, nil
		}
	}
	return false, nil
}

func normalizeName(s string) string {
	return strings.ToLower(strings.Join(strings.Fields(s), " "))
}
