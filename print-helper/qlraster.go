// Brother QL raster command language for 62 mm continuous tape (DK-22205)
// and a 62x85 mm ticket at 300 dpi.
//
// Command bytes and 62 mm pin layouts are taken from Brother's published
// Software Developer's Manuals:
//   - Raster Command Reference QL-800/810W/820NWB, v1.01
//   - Raster Command Reference QL-500/550/560/570/580N/650TD/700/1050/1060N, v6.00
//
// The brother_ql Python project (https://github.com/pklaus/brother_ql, GPL-3.0)
// was consulted as a reference for model-specific details (invalidate length,
// the extra 44-dot right offset on 4-inch heads). This file is an independent
// implementation and does not include brother_ql source code.
package main

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"image"
	"image/color"
	"image/png"
	"io"
	"strings"
)

const (
	ticketWidthMM  = 62
	ticketHeightMM = 85
	qlDPI          = 300
	// 62 mm tape is 732 dots wide at 300 dpi; 18 dots (1.5 mm) on each edge
	// are unprintable. The printable area is 696 dots (58.93 mm).
	tapeWidthDots    = 732
	printableDots    = 696
	unprintableSide  = 18   // (732-696)/2
	ticketHeightDots = 1004 // 85 mm * 300 / 25.4, rounded
	feedMarginDots   = 35   // 3 mm, official "specify margin amount" example
	mediaTypeCont    = 0x0A
	mediaWidthMM     = 62
)

// qlModel describes a hard-coded 62 mm continuous layout for one head width.
type qlModel struct {
	Name            string
	BytesPerRow     int
	LeftPins        int // official "pins for left margin" on 62 mm tape
	RightPins       int
	InvalidateBytes int
	// TwoColor means the expanded-mode two-color bit exists and must be sent as 0 (black only).
	TwoColor bool
}

func (m qlModel) rowPins() int { return m.BytesPerRow * 8 }

var (
	// QL-800 / 810W / 820NWB (and other 720-pin / 90-byte heads used with 62 mm tape).
	ql800 = qlModel{
		Name: "QL-800", BytesPerRow: 90, LeftPins: 12, RightPins: 12,
		InvalidateBytes: 400, TwoColor: true,
	}
	// QL-1060N / QL-1050: 4-inch (1296-pin / 162-byte) head. 62 mm tape sits
	// toward the left of the head: 544 left, 696 print, 56 right (official table).
	// The 56-dot right margin is 12 (shared 62 mm offset) + 44 (wide-head extra).
	ql1060n = qlModel{
		Name: "QL-1060N", BytesPerRow: 162, LeftPins: 544, RightPins: 56,
		InvalidateBytes: 200, TwoColor: false,
	}
)

func resolveQLModel(name string) (qlModel, error) {
	n := strings.ToUpper(strings.TrimSpace(name))
	n = strings.ReplaceAll(n, " ", "")
	switch {
	case n == "":
		return qlModel{}, fmt.Errorf("set direct_model (QL-800 or QL-1060N) or use a printer name that contains the model")
	case strings.Contains(n, "QL-1060") || strings.Contains(n, "QL1060") ||
		strings.Contains(n, "QL-1050") || strings.Contains(n, "QL1050"):
		return ql1060n, nil
	case strings.Contains(n, "QL-800") || strings.Contains(n, "QL800") ||
		strings.Contains(n, "QL-810") || strings.Contains(n, "QL810") ||
		strings.Contains(n, "QL-820") || strings.Contains(n, "QL820"):
		return ql800, nil
	default:
		return qlModel{}, fmt.Errorf("unknown direct model %q (use QL-800 or QL-1060N)", name)
	}
}

// decodeTicketImage reads a PNG (or any image.Image) and returns a 696-wide
// 1-bit bitmap (true = black/print) with one row per slice, height typically 1004.
func decodeTicketImage(r io.Reader) ([][]bool, error) {
	img, err := png.Decode(r)
	if err != nil {
		return nil, fmt.Errorf("direct mode needs a PNG of the ticket: %w", err)
	}
	return ticketBitsFromImage(img)
}

func ticketBitsFromImage(img image.Image) ([][]bool, error) {
	b := img.Bounds()
	w, h := b.Dx(), b.Dy()
	if w <= 0 || h <= 0 {
		return nil, fmt.Errorf("empty ticket image")
	}
	// A 696-dot-wide image is already the printable area. Any other width is
	// treated as the full 62 mm ticket (732 dots at 300 dpi) and the 1.5 mm
	// unprintable edges are cropped.
	rows := make([][]bool, h)
	if w == printableDots {
		for y := 0; y < h; y++ {
			row := make([]bool, printableDots)
			for x := 0; x < w; x++ {
				if pixelIsBlack(img.At(b.Min.X+x, b.Min.Y+y)) {
					row[x] = true
				}
			}
			rows[y] = row
		}
		return rows, nil
	}
	for y := 0; y < h; y++ {
		row := make([]bool, printableDots)
		for px := 0; px < printableDots; px++ {
			sx := (px + unprintableSide) * w / tapeWidthDots
			if sx >= w {
				sx = w - 1
			}
			if pixelIsBlack(img.At(b.Min.X+sx, b.Min.Y+y)) {
				row[px] = true
			}
		}
		rows[y] = row
	}
	return rows, nil
}

func pixelIsBlack(c color.Color) bool {
	r, g, b, a := c.RGBA() // 16-bit
	if a < 0x4000 {
		return false
	}
	// Rec. 601 luma; ink is anything darker than mid-grey.
	y := (uint32(r)*299 + uint32(g)*587 + uint32(b)*114) / 1000
	return y < 0x8000
}

// buildQLJob returns a complete raster job for one 62x85 mm ticket, black only, cut at end.
func buildQLJob(model qlModel, rows [][]bool) ([]byte, error) {
	if len(rows) == 0 {
		return nil, fmt.Errorf("no ticket rows to print")
	}
	if model.LeftPins+printableDots+model.RightPins != model.rowPins() {
		return nil, fmt.Errorf("internal pin layout error for %s", model.Name)
	}
	var buf bytes.Buffer
	buf.Write(bytes.Repeat([]byte{0}, model.InvalidateBytes))
	buf.Write([]byte{0x1B, 0x40})             // ESC @ initialize
	buf.Write([]byte{0x1B, 0x69, 0x61, 0x01}) // ESC i a 1: raster mode

	// ESC i z: print information (recovery on, quality, type+width+length valid).
	n1 := byte(0x80 | 0x40 | 0x08 | 0x04 | 0x02)
	buf.Write([]byte{0x1B, 0x69, 0x7A, n1, mediaTypeCont, mediaWidthMM, 0})
	var rastNum [4]byte
	binary.LittleEndian.PutUint32(rastNum[:], uint32(len(rows)))
	buf.Write(rastNum[:])
	buf.Write([]byte{0, 0}) // starting page, reserved

	buf.Write([]byte{0x1B, 0x69, 0x4D, 0x40}) // ESC i M: auto cut
	buf.Write([]byte{0x1B, 0x69, 0x41, 0x01}) // ESC i A: cut every 1
	// ESC i K: cut at end (bit 3), two-color off (bit 0), 300 dpi (bit 6 off).
	buf.Write([]byte{0x1B, 0x69, 0x4B, 0x08})
	var margin [2]byte
	binary.LittleEndian.PutUint16(margin[:], feedMarginDots)
	buf.Write([]byte{0x1B, 0x69, 0x64})
	buf.Write(margin[:]) // 3 mm feed margin

	for _, row := range rows {
		line, err := packQLRow(model, row)
		if err != nil {
			return nil, err
		}
		// g {s=0} {n} data. n is always the full row for uncompressed data.
		buf.Write([]byte{0x67, 0x00, byte(model.BytesPerRow)})
		buf.Write(line)
	}
	buf.Write([]byte{0x1A}) // Control-Z: print last page with feed (and cut at end)
	return buf.Bytes(), nil
}

// packQLRow packs 696 printable dots into a full head row. Bits are sent
// left-to-right on the tape, MSB first in each byte, matching Brother's
// worked example of a solid line on 62 mm tape (00 0F, then FF…, F0 00
// on a 90-byte QL-800 row).
func packQLRow(model qlModel, print []bool) ([]byte, error) {
	if len(print) != printableDots {
		return nil, fmt.Errorf("row is %d dots, want %d", len(print), printableDots)
	}
	out := make([]byte, model.BytesPerRow)
	set := func(pin int) {
		if pin < 0 || pin >= model.rowPins() {
			return
		}
		out[pin/8] |= 0x80 >> uint(pin%8)
	}
	for i, on := range print {
		if on {
			set(model.LeftPins + i)
		}
	}
	return out, nil
}
