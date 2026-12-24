package main

import (
	"archive/zip"
	"bytes"
	"errors"
	"fmt"
	"path/filepath"
	"regexp"
	"strings"
)

const (
	platformFC       = "fc"
	platformArcade   = "arcade"
	platformNeoGeo   = "neogeo"
	maxArcadeROM     = 128 * 1024 * 1024
	maxPlatformBIOS  = 8 * 1024 * 1024
	maxArchiveName   = 120
	platformAssetBio = "bios"
)

type catalogPlatform struct {
	Key          string
	Name         string
	MaxROM       int
	Archive      bool
	RequiresBIOS bool
}

var catalogPlatforms = []catalogPlatform{
	{Key: platformFC, Name: "FC / NES", MaxROM: maxROM},
	{Key: platformArcade, Name: "街机 / FBNeo", MaxROM: maxArcadeROM, Archive: true},
	{Key: platformNeoGeo, Name: "Neo Geo", MaxROM: maxArcadeROM, Archive: true, RequiresBIOS: true},
}

var catalogPlatformByKey = func() map[string]catalogPlatform {
	result := make(map[string]catalogPlatform, len(catalogPlatforms))
	for _, platform := range catalogPlatforms {
		result[platform.Key] = platform
	}
	return result
}()

var archiveFileNamePattern = regexp.MustCompile(`^[a-z0-9][a-z0-9._-]{0,119}$`)

// parsePlatformFilter keeps the pre-platform API behavior: callers that do
// not specify a platform continue to receive only FC games. New clients ask
// for each machine type explicitly.
func parsePlatformFilter(values []string) ([]string, error) {
	if len(values) == 0 {
		return []string{platformFC}, nil
	}
	seen := map[string]bool{}
	var platforms []string
	for _, value := range values {
		for _, part := range strings.Split(value, ",") {
			key := strings.ToLower(strings.TrimSpace(part))
			if key == "" {
				continue
			}
			if _, ok := catalogPlatformByKey[key]; !ok {
				return nil, fmt.Errorf("unknown platform %q", key)
			}
			if !seen[key] {
				seen[key] = true
				platforms = append(platforms, key)
			}
		}
	}
	if len(platforms) == 0 {
		return []string{platformFC}, nil
	}
	return platforms, nil
}

func maxROMForPlatform(platform string) int {
	if definition, ok := catalogPlatformByKey[platform]; ok {
		return definition.MaxROM
	}
	return maxROM
}

func normalizeArchiveFileName(name string) (string, error) {
	name = strings.TrimSpace(name)
	if index := strings.LastIndexAny(name, `/\`); index >= 0 {
		name = name[index+1:]
	}
	name = strings.ToLower(name)
	if !archiveFileNamePattern.MatchString(name) || len(name) > maxArchiveName ||
		strings.HasSuffix(name, ".") {
		return "", errors.New("街机 ROM 集文件名只能包含字母、数字、点、下划线和连字符")
	}
	switch filepath.Ext(name) {
	case ".zip", ".7z":
	default:
		return "", errors.New("街机 ROM 集必须是 .zip 或 .7z 文件")
	}
	return name, nil
}

func validateArchiveROM(data []byte, extension string) error {
	switch extension {
	case ".zip":
		reader, err := zip.NewReader(bytes.NewReader(data), int64(len(data)))
		if err != nil || len(reader.File) == 0 {
			return errors.New("街机 ZIP ROM 集无效、为空或已损坏")
		}
	case ".7z":
		if len(data) < 32 || !bytes.HasPrefix(data, []byte{0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C}) {
			return errors.New("街机 7z ROM 集无效或已损坏")
		}
	default:
		return errors.New("街机 ROM 集必须是 .zip 或 .7z 文件")
	}
	return nil
}

// validateManagedROM checks an upload against the selected machine type and
// returns the normalized stored filename. Its extension also drives the
// platform-specific OSS prefix, so a ROM can never cross categories.
func validateManagedROM(platform, fileName string, data []byte) (string, error) {
	definition, ok := catalogPlatformByKey[platform]
	if !ok {
		return "", errors.New("请选择有效的游戏机种")
	}
	if len(data) == 0 || len(data) > definition.MaxROM {
		if definition.Archive {
			return "", fmt.Errorf("街机 ROM 集大小必须在 1 字节到 %d MiB 之间", definition.MaxROM/(1024*1024))
		}
		return "", errors.New("NES 文件无效或已截断")
	}
	if !definition.Archive {
		if len(data) < 16 || !validateNES(data) {
			return "", errors.New("NES 文件无效或已截断")
		}
		return "game.nes", nil
	}
	name, err := normalizeArchiveFileName(fileName)
	if err != nil {
		return "", err
	}
	if err := validateArchiveROM(data, filepath.Ext(name)); err != nil {
		return "", err
	}
	return name, nil
}

func validateManagedBIOS(platform, fileName string, data []byte) (string, error) {
	definition, ok := catalogPlatformByKey[platform]
	if !ok || !definition.RequiresBIOS {
		return "", errors.New("只有 Neo Geo 游戏需要上传 BIOS")
	}
	if len(data) == 0 || len(data) > maxPlatformBIOS {
		return "", errors.New("Neo Geo BIOS 大小必须在 1 字节到 8 MiB 之间")
	}
	name := strings.ToLower(filepath.Base(strings.TrimSpace(fileName)))
	if name != "neogeo.zip" {
		return "", errors.New("Neo Geo BIOS 文件必须命名为 neogeo.zip")
	}
	if err := validateArchiveROM(data, ".zip"); err != nil {
		return "", errors.New("Neo Geo BIOS 不是有效的 ZIP 文件")
	}
	return name, nil
}

func platformROMKey(platform, digest, fileName string) string {
	if platform == platformFC {
		return "fc/roms/" + digest + ".nes"
	}
	return platform + "/roms/" + digest + "/" + fileName
}

func platformCoverKey(platform, digest, extension string) string {
	return platform + "/covers/" + digest + extension
}

func platformBIOSKey(platform, digest string) string {
	return platform + "/bios/" + digest + ".zip"
}
