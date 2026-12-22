package main

import (
	"bytes"
	"errors"
	"fmt"
	"regexp"
	"strconv"
	"strings"
	"unicode/utf8"

	"golang.org/x/text/encoding/simplifiedchinese"
	"golang.org/x/text/encoding/unicode"
)

const maxCHT = 128 * 1024
const maxCheats = 256
const maxCheatWrites = 128

var codeAddress = regexp.MustCompile(`^[[:xdigit:]]{1,4}$`)
var codeByte = regexp.MustCompile(`^[[:xdigit:]]{1,2}$`)

type catalogCheat struct {
	Group  string `json:"group"`
	Title  string `json:"title"`
	Writes []int  `json:"writes"`
}

type cheatImport struct {
	Name    string         `json:"gameName,omitempty"`
	Entries []catalogCheat `json:"entries"`
	Skipped int            `json:"skipped"`
}

func textCHT(data []byte) (string, error) {
	var err error
	switch {
	case bytes.HasPrefix(data, []byte{0xff, 0xfe}):
		data, err = unicode.UTF16(unicode.LittleEndian, unicode.ExpectBOM).NewDecoder().Bytes(data)
	case bytes.HasPrefix(data, []byte{0xfe, 0xff}):
		data, err = unicode.UTF16(unicode.BigEndian, unicode.ExpectBOM).NewDecoder().Bytes(data)
	case !utf8.Valid(data):
		data, err = simplifiedchinese.GB18030.NewDecoder().Bytes(data)
	}
	if err != nil || !utf8.Valid(data) || bytes.ContainsRune(data, 0) || bytes.ContainsRune(data, utf8.RuneError) {
		return "", errors.New("无法读取金手指文件的文本编码")
	}
	return strings.TrimPrefix(string(data), "\uFEFF"), nil
}

func limitText(text string, limit int) string {
	for index, value := range text {
		size := 1
		if value > 0xffff {
			size = 2
		}
		if limit < size {
			return text[:index]
		}
		limit -= size
	}
	return text
}

func parseCHT(data []byte) (cheatImport, error) {
	var result cheatImport
	if len(data) == 0 || len(data) > maxCHT {
		return result, errors.New("金手指文件为空或超过 128 KiB")
	}
	text, err := textCHT(data)
	if err != nil {
		return result, err
	}
	section := ""
	seen := map[string]bool{}
	for _, line := range strings.Split(text, "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, ";") || strings.HasPrefix(line, "#") || strings.HasPrefix(line, "//") {
			continue
		}
		if strings.HasPrefix(line, "[") && strings.HasSuffix(line, "]") {
			section = limitText(strings.TrimSpace(line[1:len(line)-1]), 100)
			if section == "$" {
				section = "金钱"
			}
			continue
		}
		if section == "" {
			continue
		}
		label, value, ok := strings.Cut(line, "=")
		if !ok {
			label, value = "", line
		}
		label, value = strings.TrimSpace(label), strings.TrimSpace(value)
		if strings.EqualFold(section, "GameInfo") {
			switch strings.ToUpper(label) {
			case "NAME":
				result.Name = limitText(value, 160)
			case "SYSTEM":
				if system := strings.ToUpper(value); system != "FC" && system != "NES" && system != "FAMICOM" {
					return cheatImport{}, errors.New("这份文件不是 FC 金手指")
				}
			}
			continue
		}
		if strings.EqualFold(label, "OFF") {
			continue
		}
		writes := parseCHTWrites(value)
		if len(writes) == 0 || len(result.Entries) == maxCheats {
			result.Skipped++
			continue
		}
		title := section
		if label != "" && !strings.EqualFold(label, "ON") && len(parseCHTWrites(label)) == 0 {
			title = limitText(section+" · "+label, 180)
		}
		key := fmt.Sprint(section, "\x00", title, "\x00", writes)
		if !seen[key] {
			seen[key] = true
			result.Entries = append(result.Entries, catalogCheat{section, title, writes})
		}
	}
	if len(result.Entries) == 0 {
		return result, fmt.Errorf("没有可用的 EmuCheat FC 条目（跳过 %d 行）", result.Skipped)
	}
	return result, nil
}

func parseCHTWrites(value string) []int {
	var writes []int
	offsets := map[int]int{}
	count := 0
	parts := strings.Split(value, ";")
	for len(parts) > 0 && strings.TrimSpace(parts[len(parts)-1]) == "" {
		parts = parts[:len(parts)-1]
	}
	for _, part := range parts {
		fields := strings.Split(part, ",")
		start := strings.TrimSpace(fields[0])
		if len(fields) < 2 || !codeAddress.MatchString(start) {
			return nil
		}
		base, _ := strconv.ParseInt(start, 16, 32)
		for i, field := range fields[1:] {
			count++
			field = strings.TrimSpace(field)
			if count > maxCheatWrites || !codeByte.MatchString(field) {
				return nil
			}
			offset := int(base) + i
			switch {
			case offset < 0x2800:
			case offset >= 0x6000 && offset <= 0x7fff:
				offset -= 0x5800
			default:
				return nil
			}
			value, _ := strconv.ParseInt(field, 16, 32)
			packed := offset<<8 | int(value)
			if index, exists := offsets[offset]; exists {
				writes[index] = packed
			} else {
				offsets[offset] = len(writes)
				writes = append(writes, packed)
			}
		}
	}
	return writes
}
