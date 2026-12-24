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
var arcadeCodeAddress = regexp.MustCompile(`^[[:xdigit:]]{1,6}$`)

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

// parseCHT parses EmuCheat-style .cht files for the selected platform.
// FC files use NES CPU/PRG RAM offsets; arcade files use FBNeo/Neo Geo
// work-RAM addresses, with the optional 0x100000 bank prefix some cheat
// collections use.
func parseCHT(data []byte, platform string) (cheatImport, error) {
	var result cheatImport
	if len(data) == 0 || len(data) > maxCHT {
		return result, errors.New("金手指文件为空或超过 128 KiB")
	}
	if platform == "" {
		platform = platformFC
	}
	if _, ok := catalogPlatformByKey[platform]; !ok {
		return result, errors.New("请选择有效的游戏分类")
	}
	arcade := platform == platformArcade
	text, err := textCHT(data)
	if err != nil {
		return result, err
	}
	type section struct {
		name  string
		lines []string
	}
	var sections []section
	for _, raw := range strings.Split(text, "\n") {
		line := strings.TrimSpace(raw)
		if line == "" || strings.HasPrefix(line, ";") || strings.HasPrefix(line, "#") || strings.HasPrefix(line, "//") {
			continue
		}
		if strings.HasPrefix(line, "[") && strings.HasSuffix(line, "]") {
			name := limitText(strings.TrimSpace(line[1:len(line)-1]), 100)
			if name == "$" {
				name = "金钱"
			}
			sections = append(sections, section{name: name})
			continue
		}
		if len(sections) == 0 {
			continue
		}
		sections[len(sections)-1].lines = append(sections[len(sections)-1].lines, line)
	}
	seen := map[string]bool{}
	for _, sec := range sections {
		if strings.EqualFold(sec.name, "GameInfo") {
			for _, line := range sec.lines {
				label, value, ok := strings.Cut(line, "=")
				if !ok {
					continue
				}
				label, value = strings.TrimSpace(label), strings.TrimSpace(value)
				switch strings.ToUpper(label) {
				case "NAME":
					result.Name = limitText(value, 160)
				case "SYSTEM":
					system := strings.ToUpper(value)
					// EmuCheat's arcade library labels some Neo Geo hacks
					// as CPS2, so the arcade format does not trust System.
					if !arcade && system != "FC" && system != "NES" && system != "FAMICOM" {
						return cheatImport{}, errors.New("这份文件不是 FC 金手指")
					}
				}
			}
			continue
		}
		if sec.name == "" {
			continue
		}
		altName := ""
		for _, line := range sec.lines {
			label, value, ok := strings.Cut(line, "=")
			if ok && strings.EqualFold(strings.TrimSpace(label), "Name") {
				altName = limitText(strings.TrimSpace(value), 100)
				break
			}
		}
		group := sec.name
		if altName != "" {
			group = altName
		}
		for _, line := range sec.lines {
			label, value, ok := strings.Cut(line, "=")
			if !ok {
				label, value = "", line
			}
			label, value = strings.TrimSpace(label), strings.TrimSpace(value)
			if altName != "" {
				if strings.EqualFold(label, "Name") || label == "0" {
					continue
				}
				if strings.HasPrefix(strings.ToUpper(value), "ON,") {
					value = value[3:]
				}
			}
			if strings.EqualFold(label, "OFF") || strings.HasPrefix(strings.ToUpper(value), "OFF") {
				continue
			}
			writes := parseCHTWritesFor(value, arcade)
			if len(writes) == 0 || len(result.Entries) == maxCheats {
				result.Skipped++
				continue
			}
			title := group
			if label != "" && !strings.EqualFold(label, "ON") && len(parseCHTWritesFor(label, arcade)) == 0 {
				title = limitText(group+" · "+label, 180)
			}
			// Sections named via "Name=" use "0=OFF,..." and "1=ON,..."
			// lines; "1" is the enabled option and reads as "开启" on the client.
			if altName != "" && (strings.EqualFold(label, "ON") || label == "1") {
				title = group
			}
			key := fmt.Sprint(group, "\x00", title, "\x00", writes)
			if !seen[key] {
				seen[key] = true
				result.Entries = append(result.Entries, catalogCheat{group, title, writes})
			}
		}
	}
	if len(result.Entries) == 0 {
		if arcade {
			return result, fmt.Errorf("没有可用的街机金手指条目（跳过 %d 行）", result.Skipped)
		}
		return result, fmt.Errorf("没有可用的 EmuCheat FC 条目（跳过 %d 行）", result.Skipped)
	}
	return result, nil
}

func parseCHTWritesFor(value string, arcade bool) []int {
	if arcade {
		return parseArcadeCHTWrites(value)
	}
	return parseCHTWrites(value)
}

// parseArcadeCHTWrites packs each write as address<<8|value, with 16-bit
// Neo Geo work-RAM addresses. "10edec" and "edec" address the same byte.
func parseArcadeCHTWrites(value string) []int {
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
		if len(fields) < 2 || !arcadeCodeAddress.MatchString(start) {
			return nil
		}
		base, _ := strconv.ParseInt(start, 16, 32)
		if base >= 0x100000 && base <= 0x10ffff {
			base -= 0x100000
		}
		for i, field := range fields[1:] {
			count++
			field = strings.TrimSpace(field)
			if count > maxCheatWrites || !codeByte.MatchString(field) {
				return nil
			}
			offset := int(base) + i
			if offset < 0 || offset > 0xffff {
				return nil
			}
			byteValue, _ := strconv.ParseInt(field, 16, 32)
			packed := offset<<8 | int(byteValue)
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
