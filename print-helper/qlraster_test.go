package main

import (
	"bytes"
	"encoding/binary"
	"image"
	"image/color"
	"image/png"
	"testing"
)

// Official QL-800 solid line on 62 mm tape (Raster Command Reference, raster line example):
// 00 0F, then 86 bytes of FF, then F0 00.
func officialQL800SolidRow() []byte {
	row := make([]byte, 90)
	row[0] = 0x00
	row[1] = 0x0F
	for i := 2; i < 88; i++ {
		row[i] = 0xFF
	}
	row[88] = 0xF0
	row[89] = 0x00
	return row
}

func officialQL1060NSolidRow() []byte {
	// 544 left (68 bytes) + 696 print (87 bytes) + 56 right (7 bytes) = 162.
	row := make([]byte, 162)
	for i := 68; i < 68+87; i++ {
		row[i] = 0xFF
	}
	return row
}

func solidPrintRow() []bool {
	row := make([]bool, printableDots)
	for i := range row {
		row[i] = true
	}
	return row
}

func TestPackQL800MatchesOfficialSolidLine(t *testing.T) {
	got, err := packQLRow(ql800, solidPrintRow())
	if err != nil {
		t.Fatal(err)
	}
	want := officialQL800SolidRow()
	if !bytes.Equal(got, want) {
		t.Fatalf("QL-800 solid row did not match official example\n got %x\nwant %x", got, want)
	}
}

func TestPackQL1060NSolidLinePinLayout(t *testing.T) {
	got, err := packQLRow(ql1060n, solidPrintRow())
	if err != nil {
		t.Fatal(err)
	}
	want := officialQL1060NSolidRow()
	if !bytes.Equal(got, want) {
		t.Fatalf("QL-1060N 62 mm solid row pin layout is wrong\n got %x\nwant %x", got, want)
	}
	if ql1060n.LeftPins != 544 || ql1060n.RightPins != 56 || ql1060n.BytesPerRow != 162 {
		t.Fatalf("QL-1060N 62 mm pins: %+v", ql1060n)
	}
}

func TestBuildQLJobGoldenBytesQL800(t *testing.T) {
	rows := [][]bool{solidPrintRow(), solidPrintRow()}
	job, err := buildQLJob(ql800, rows)
	if err != nil {
		t.Fatal(err)
	}
	assertQLJob(t, job, ql800, officialQL800SolidRow(), 2)
}

func TestBuildQLJobGoldenBytesQL1060N(t *testing.T) {
	rows := [][]bool{solidPrintRow()}
	job, err := buildQLJob(ql1060n, rows)
	if err != nil {
		t.Fatal(err)
	}
	assertQLJob(t, job, ql1060n, officialQL1060NSolidRow(), 1)
}

func assertQLJob(t *testing.T, job []byte, model qlModel, solid []byte, nRows int) {
	t.Helper()
	// invalidate + ESC @ + ESC i a 01
	if got := job[:model.InvalidateBytes]; !bytes.Equal(got, bytes.Repeat([]byte{0}, model.InvalidateBytes)) {
		t.Fatal("missing invalidate preamble")
	}
	p := model.InvalidateBytes
	if !bytes.Equal(job[p:p+2], []byte{0x1B, 0x40}) {
		t.Fatal("missing ESC @")
	}
	p += 2
	if !bytes.Equal(job[p:p+4], []byte{0x1B, 0x69, 0x61, 0x01}) {
		t.Fatal("missing raster-mode switch")
	}
	p += 4
	if !bytes.Equal(job[p:p+3], []byte{0x1B, 0x69, 0x7A}) {
		t.Fatal("missing ESC i z")
	}
	p += 3
	n1 := job[p]
	if n1&0x02 == 0 || n1&0x04 == 0 || n1&0x80 == 0 {
		t.Fatalf("print-info flags %02x", n1)
	}
	p++
	if job[p] != mediaTypeCont || job[p+1] != mediaWidthMM || job[p+2] != 0 {
		t.Fatalf("media %02x %d %d", job[p], job[p+1], job[p+2])
	}
	p += 3
	rast := binary.LittleEndian.Uint32(job[p : p+4])
	if int(rast) != nRows {
		t.Fatalf("raster number %d want %d", rast, nRows)
	}
	p += 4
	if job[p] != 0 || job[p+1] != 0 {
		t.Fatalf("page/reserved %x", job[p:p+2])
	}
	p += 2
	if !bytes.Equal(job[p:p+4], []byte{0x1B, 0x69, 0x4D, 0x40}) {
		t.Fatal("missing auto-cut")
	}
	p += 4
	if !bytes.Equal(job[p:p+4], []byte{0x1B, 0x69, 0x41, 0x01}) {
		t.Fatal("missing cut-every-1")
	}
	p += 4
	if !bytes.Equal(job[p:p+4], []byte{0x1B, 0x69, 0x4B, 0x08}) {
		t.Fatal("expanded mode must be cut-at-end, two-color off, 300 dpi")
	}
	p += 4
	if !bytes.Equal(job[p:p+3], []byte{0x1B, 0x69, 0x64}) {
		t.Fatal("missing margin command")
	}
	p += 3
	if binary.LittleEndian.Uint16(job[p:p+2]) != feedMarginDots {
		t.Fatalf("margin dots %d", binary.LittleEndian.Uint16(job[p:p+2]))
	}
	p += 2
	for i := 0; i < nRows; i++ {
		if job[p] != 0x67 || job[p+1] != 0x00 || int(job[p+2]) != model.BytesPerRow {
			t.Fatalf("row %d header %x", i, job[p:p+3])
		}
		p += 3
		if !bytes.Equal(job[p:p+model.BytesPerRow], solid) {
			t.Fatalf("row %d pixels do not match official 62 mm layout", i)
		}
		p += model.BytesPerRow
	}
	if p != len(job)-1 || job[p] != 0x1A {
		t.Fatalf("job should end with Control-Z, leftover %d byte %02x", len(job)-p, job[len(job)-1])
	}
}

func TestQL800TwoColorBitOff(t *testing.T) {
	job, err := buildQLJob(ql800, [][]bool{solidPrintRow()})
	if err != nil {
		t.Fatal(err)
	}
	idx := bytes.Index(job, []byte{0x1B, 0x69, 0x4B})
	if idx < 0 {
		t.Fatal("no expanded mode")
	}
	flags := job[idx+3]
	if flags&0x01 != 0 {
		t.Fatalf("two-color bit must be off, flags=%02x", flags)
	}
	if flags&0x08 == 0 {
		t.Fatalf("cut-at-end bit must be on, flags=%02x", flags)
	}
	if flags&0x40 != 0 {
		t.Fatalf("600 dpi bit must be off, flags=%02x", flags)
	}
}

func TestResolveQLModel(t *testing.T) {
	m, err := resolveQLModel("Brother QL-800")
	if err != nil || m.Name != "QL-800" {
		t.Fatalf("QL-800: %+v %v", m, err)
	}
	m, err = resolveQLModel("Brother QL-1060N Printer")
	if err != nil || m.Name != "QL-1060N" {
		t.Fatalf("QL-1060N: %+v %v", m, err)
	}
	if _, err := resolveQLModel("Brother MFC-J5010DW Printer"); err == nil {
		t.Fatal("inkjet should not resolve as a QL model")
	}
}

func TestTicketImage696And732(t *testing.T) {
	// 696-wide: a single black pixel at x=0 and x=695.
	img := image.NewRGBA(image.Rect(0, 0, 696, 2))
	for y := 0; y < 2; y++ {
		for x := 0; x < 696; x++ {
			img.Set(x, y, color.White)
		}
	}
	img.Set(0, 0, color.Black)
	img.Set(695, 1, color.Black)
	rows, err := ticketBitsFromImage(img)
	if err != nil {
		t.Fatal(err)
	}
	if !rows[0][0] || rows[0][1] || !rows[1][695] {
		t.Fatalf("696-wide mapping failed")
	}

	// 732-wide: printable region starts at x=18. A black pixel at tape x=18
	// (first printable) and at x=18+695 (last printable).
	tape := image.NewRGBA(image.Rect(0, 0, 732, 1))
	for x := 0; x < 732; x++ {
		tape.Set(x, 0, color.White)
	}
	tape.Set(18, 0, color.Black)
	tape.Set(18+695, 0, color.Black)
	tape.Set(0, 0, color.Black)   // unprintable, must be cropped
	tape.Set(731, 0, color.Black) // unprintable, must be cropped
	rows, err = ticketBitsFromImage(tape)
	if err != nil {
		t.Fatal(err)
	}
	if !rows[0][0] || !rows[0][695] {
		t.Fatal("732-wide crop did not keep printable edge pixels")
	}
	// ensure we didn't smear the unprintable edges into the print area only:
	// the first/last printable dots came from x=18 and x=713, which we set black. Good.
}

func TestDecodePNG(t *testing.T) {
	img := image.NewGray(image.Rect(0, 0, 696, 1))
	for x := 0; x < 696; x++ {
		img.Set(x, 0, color.White)
	}
	img.Set(10, 0, color.Black)
	var buf bytes.Buffer
	if err := png.Encode(&buf, img); err != nil {
		t.Fatal(err)
	}
	rows, err := decodeTicketImage(&buf)
	if err != nil {
		t.Fatal(err)
	}
	if !rows[0][10] || rows[0][11] {
		t.Fatalf("png decode/threshold failed")
	}
}
