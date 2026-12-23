package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"crypto/x509"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"syscall"
	"time"
)

const (
	packageName = "dev.gamesimulation.fc.release"
	publicFeed  = "http://oss-kr-rewind.kinokoko.online/android"
	latestKey   = "android/latest.json"
	lockKey     = "android/.publish-lock"
	maxIndex    = 32 * 1024
	maxAPK      = 512 * 1024 * 1024
	maxCode     = 2_100_000_000
)

var (
	versionPattern = regexp.MustCompile(`^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})$`)
	digestPattern  = regexp.MustCompile(`^[a-f0-9]{64}$`)
)

type manifest struct {
	Schema      int    `json:"schema"`
	PackageName string `json:"packageName"`
	VersionCode int    `json:"versionCode"`
	VersionName string `json:"versionName"`
	Size        int64  `json:"size"`
	Digest      string `json:"sha256"`
	Notes       string `json:"notes,omitempty"`
}

type envelope struct {
	Payload   []byte `json:"payload"`
	Signature []byte `json:"signature"`
}

func (m manifest) apkKey() string {
	return fmt.Sprintf("android/packages/%d-%s.apk", m.VersionCode, m.Digest)
}

func (m manifest) valid() bool {
	return m.Schema == 1 && m.PackageName == packageName && m.VersionCode > 0 && m.VersionCode <= maxCode &&
		versionPattern.MatchString(m.VersionName) && m.Size > 0 && m.Size <= maxAPK && digestPattern.MatchString(m.Digest)
}

func nextVersion(code int, name string, published *manifest) (int, string, error) {
	if published != nil && published.VersionCode >= code {
		code, name = published.VersionCode, published.VersionName
	}
	match := versionPattern.FindStringSubmatch(name)
	if code < 1 || code >= maxCode || match == nil {
		return 0, "", errors.New("版本号已达上限或格式无效")
	}
	patch, _ := strconv.Atoi(match[3])
	if patch == 999_999_999 {
		return 0, "", errors.New("展示版本的补丁号已达上限")
	}
	return code + 1, fmt.Sprintf("%s.%s.%d", match[1], match[2], patch+1), nil
}

func env(name, fallback string) string {
	if value := strings.TrimSpace(os.Getenv(name)); value != "" {
		return value
	}
	return fallback
}

func main() {
	notes := flag.String("notes", "", "发布说明")
	offline := flag.Bool("offline", false, "用 Gradle 的离线模式构建")
	flag.Parse()
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	if err := run(ctx, *notes, *offline); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func run(ctx context.Context, notes string, offline bool) (err error) {
	if len(notes) > 2048 {
		return errors.New("发布说明不能超过 2048 字节")
	}
	android, err := filepath.Abs("../android")
	if err != nil {
		return err
	}
	feed := strings.TrimRight(env("REWIND_ANDROID_UPDATE_BASE_URL", publicFeed), "/")
	feedURL, err := url.Parse(feed)
	if err != nil || !webURL(feedURL) || feedURL.EscapedPath() != "/android" {
		return errors.New("REWIND_ANDROID_UPDATE_BASE_URL 必须指向 HTTP 或 HTTPS 的 /android 更新目录")
	}
	code, err := strconv.Atoi(env("REWIND_ANDROID_VERSION_CODE", "10"))
	name := env("REWIND_ANDROID_VERSION_NAME", "0.10.0")
	if err != nil || code < 1 || code >= maxCode || !versionPattern.MatchString(name) {
		return errors.New("请配置有效的 REWIND_ANDROID_VERSION_CODE 和 REWIND_ANDROID_VERSION_NAME")
	}
	der, err := signWithKeystore(ctx, android, "certificate", nil)
	if err != nil {
		return fmt.Errorf("读取 APK 签名证书: %w", err)
	}
	cert, err := x509.ParseCertificate(der)
	if err != nil {
		return err
	}

	bucket, err := newReleaseBucket()
	if err != nil {
		return err
	}
	if err := bucket.checkPublicRead(ctx); err != nil {
		return err
	}
	if err := bucket.lock(ctx); err != nil {
		return fmt.Errorf("获取 OSS 发布锁: %w", err)
	}
	defer func() {
		releaseCtx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
		defer cancel()
		if unlockErr := bucket.unlock(releaseCtx); unlockErr != nil {
			err = errors.Join(err, fmt.Errorf("释放 OSS 发布锁: %w", unlockErr))
		}
	}()
	previous, err := readPublished(ctx, bucket, cert)
	if err != nil {
		return err
	}
	code, name, err = nextVersion(code, name, previous)
	if err != nil {
		return err
	}
	buildRoot := filepath.Join(android, "build")
	if err := os.MkdirAll(buildRoot, 0755); err != nil {
		return err
	}
	work, err := os.MkdirTemp(buildRoot, "oss-build-")
	if err != nil {
		return err
	}
	defer os.RemoveAll(work)
	fmt.Printf("构建 Rewind 正式版 %s（%d）\n", name, code)
	apk, err := buildAPK(ctx, android, work, feed, code, name, offline)
	if err != nil {
		return err
	}
	file, err := os.Open(apk)
	if err != nil {
		return err
	}
	defer file.Close()
	digest, size, err := hashAPK(file)
	if err != nil {
		return err
	}
	if _, err := file.Seek(0, io.SeekStart); err != nil {
		return err
	}
	release := manifest{1, packageName, code, name, size, digest, notes}
	payload, err := json.Marshal(release)
	if err != nil {
		return err
	}
	signature, err := signWithKeystore(ctx, android, "sign", payload)
	if err != nil {
		return err
	}
	index, err := json.Marshal(envelope{payload, signature})
	if err != nil {
		return err
	}
	if len(index) > maxIndex {
		return errors.New("签名清单超过大小限制")
	}
	public := &http.Client{Timeout: 3 * time.Minute, CheckRedirect: func(*http.Request, []*http.Request) error {
		return http.ErrUseLastResponse
	}}
	assetURL := feed + strings.TrimPrefix(release.apkKey(), "android")
	if err := bucket.putAPK(ctx, file, release); err != nil {
		return fmt.Errorf("上传 APK: %w", err)
	}
	if err := verifyPublic(ctx, public, assetURL, release.Digest, release.Size); err != nil {
		return fmt.Errorf("验证 APK 匿名下载: %w", err)
	}
	if err := bucket.putIndex(ctx, index); err != nil {
		return fmt.Errorf("上传更新清单: %w", err)
	}
	if err := saveLocalVersion(android, code, name); err != nil {
		return fmt.Errorf("清单已上传，保存本地版本号失败: %w", err)
	}
	indexHash := fmt.Sprintf("%x", sha256.Sum256(index))
	if err := verifyPublic(ctx, public, feed+"/latest.json", indexHash, int64(len(index))); err != nil {
		return fmt.Errorf("清单已上传，验证匿名读取失败: %w", err)
	}
	fmt.Printf("已发布 %s（%d）\n%s\n", name, code, assetURL)
	return nil
}

func webURL(u *url.URL) bool {
	return (u.Scheme == "http" || u.Scheme == "https") && u.Hostname() != "" && u.User == nil &&
		u.RawQuery == "" && !u.ForceQuery && u.Fragment == ""
}

func buildAPK(ctx context.Context, android, work, feed string, code int, name string, offline bool) (string, error) {
	args := []string{"-PrewindVersionCode=" + strconv.Itoa(code), "-PrewindVersionName=" + name}
	if offline {
		args = append(args, "--offline")
	}
	command := exec.CommandContext(ctx, "bash", append([]string{"./build-release.sh"}, args...)...)
	command.Dir = android
	command.Env = append(os.Environ(), "REWIND_ANDROID_UPDATE_BASE_URL="+feed, "REWIND_ANDROID_BUILD_DIRECTORY="+work)
	command.Stdout, command.Stderr = os.Stdout, os.Stderr
	if err := command.Run(); err != nil {
		return "", fmt.Errorf("构建正式版 APK: %w", err)
	}
	output := filepath.Join(work, "outputs", "apk", "release")
	data, err := os.ReadFile(filepath.Join(output, "output-metadata.json"))
	if err != nil {
		return "", err
	}
	var result struct {
		ApplicationID string `json:"applicationId"`
		Elements      []struct {
			Code int    `json:"versionCode"`
			Name string `json:"versionName"`
			File string `json:"outputFile"`
		} `json:"elements"`
	}
	if err := json.Unmarshal(data, &result); err != nil {
		return "", err
	}
	if result.ApplicationID != packageName || len(result.Elements) != 1 || result.Elements[0].Code != code ||
		result.Elements[0].Name != name || result.Elements[0].File != "app-release.apk" {
		return "", errors.New("构建出的 APK 包名、签名构建产物或版本与本次发布不符")
	}
	return filepath.Join(output, "app-release.apk"), nil
}

func hashAPK(file io.Reader) (string, int64, error) {
	digest := sha256.New()
	size, err := io.Copy(digest, io.LimitReader(file, maxAPK+1))
	if err != nil {
		return "", 0, err
	}
	if size == 0 || size > maxAPK {
		return "", 0, errors.New("APK 大小超出限制")
	}
	return fmt.Sprintf("%x", digest.Sum(nil)), size, nil
}

func signWithKeystore(ctx context.Context, android, action string, data []byte) ([]byte, error) {
	java := "java"
	if home := os.Getenv("JAVA_HOME"); home != "" {
		java = filepath.Join(home, "bin", java)
	}
	command := exec.CommandContext(ctx, java, "SignUpdateManifest.java", action)
	command.Dir = android
	command.Stdin = bytes.NewReader(data)
	command.Stderr = os.Stderr
	return command.Output()
}

func readPublished(ctx context.Context, bucket *releaseBucket, cert *x509.Certificate) (*manifest, error) {
	index, err := bucket.getIndex(ctx)
	if err != nil || index == nil {
		return nil, err
	}
	algorithm := x509.SHA256WithRSA
	if cert.PublicKeyAlgorithm == x509.ECDSA {
		algorithm = x509.ECDSAWithSHA256
	}
	var signed envelope
	if json.Unmarshal(index, &signed) != nil || cert.CheckSignature(algorithm, signed.Payload, signed.Signature) != nil {
		return nil, errors.New("OSS 已发布清单的签名与当前 APK 证书不符")
	}
	var release manifest
	if json.Unmarshal(signed.Payload, &release) != nil || !release.valid() {
		return nil, errors.New("OSS 已发布清单格式无效")
	}
	return &release, nil
}

func saveLocalVersion(android string, code int, name string) error {
	file, err := os.CreateTemp(android, ".version-*")
	if err != nil {
		return err
	}
	defer os.Remove(file.Name())
	_, writeErr := fmt.Fprintf(file, "versionCode=%d\nversionName=%s\n", code, name)
	if err := errors.Join(writeErr, file.Close()); err != nil {
		return err
	}
	return os.Rename(file.Name(), filepath.Join(android, ".published-release.properties"))
}
