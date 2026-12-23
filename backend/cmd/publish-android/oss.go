package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"regexp"
	"time"

	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss"
	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss/credentials"
)

type releaseBucket struct {
	client *oss.Client
	name   *string
}

func newReleaseBucket() (*releaseBucket, error) {
	bucket := env("REWIND_ANDROID_OSS_BUCKET", "kr-rewind")
	region := env("REWIND_ANDROID_OSS_REGION", "cn-beijing")
	endpoint := env("REWIND_ANDROID_OSS_ENDPOINT", "http://oss-kr-rewind.kinokoko.online")
	uri, err := url.Parse(endpoint)
	if err != nil || !webURL(uri) || (uri.Path != "" && uri.Path != "/") {
		return nil, errors.New("REWIND_ANDROID_OSS_ENDPOINT 必须是 OSS CNAME 的 HTTP 或 HTTPS 根地址")
	}
	if !regexp.MustCompile(`^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$`).MatchString(bucket) {
		return nil, errors.New("REWIND_ANDROID_OSS_BUCKET 无效")
	}
	if os.Getenv("OSS_ACCESS_KEY_ID") == "" || os.Getenv("OSS_ACCESS_KEY_SECRET") == "" {
		return nil, errors.New("请在 oss.env 或环境变量中配置 OSS_ACCESS_KEY_ID 和 OSS_ACCESS_KEY_SECRET")
	}
	config := oss.LoadDefaultConfig().WithRegion(region).WithEndpoint(endpoint).WithUseCName(true).
		WithCredentialsProvider(credentials.NewEnvironmentVariableCredentialsProvider())
	return &releaseBucket{oss.NewClient(config), oss.Ptr(bucket)}, nil
}

func (b *releaseBucket) checkPublicRead(ctx context.Context) error {
	result, err := b.client.GetBucketPublicAccessBlock(ctx, &oss.GetBucketPublicAccessBlockRequest{Bucket: b.name})
	// Publishers with object-only credentials may be unable to read bucket settings.
	if err == nil && result.PublicAccessBlockConfiguration != nil &&
		oss.ToBool(result.PublicAccessBlockConfiguration.BlockPublicAccess) {
		return fmt.Errorf("OSS Bucket %s 开启了「阻止公共访问」，更新清单和 APK 无法公开读取", *b.name)
	}
	return nil
}

func (b *releaseBucket) lock(ctx context.Context) error {
	// OSS only honors ForbidOverwrite on buckets without enabled or suspended versioning.
	versioning, err := b.client.GetBucketVersioning(ctx, &oss.GetBucketVersioningRequest{Bucket: b.name})
	if err != nil {
		return err
	}
	if versioning.VersionStatus != nil && *versioning.VersionStatus != "" {
		return errors.New("发布锁需要 OSS Bucket 未启用版本控制")
	}
	_, err = b.client.PutObject(ctx, &oss.PutObjectRequest{
		Bucket: b.name, Key: oss.Ptr(lockKey), ForbidOverwrite: oss.Ptr("true"), Acl: oss.ObjectACLPrivate,
		Body: bytes.NewBufferString(time.Now().UTC().Format(time.RFC3339)),
	})
	var service *oss.ServiceError
	if errors.As(err, &service) && service.Code == "FileAlreadyExists" {
		return errors.New("已有发布任务持有 android/.publish-lock")
	}
	return err
}

func (b *releaseBucket) unlock(ctx context.Context) error {
	_, err := b.client.DeleteObject(ctx, &oss.DeleteObjectRequest{Bucket: b.name, Key: oss.Ptr(lockKey)})
	return err
}

func (b *releaseBucket) getIndex(ctx context.Context) ([]byte, error) {
	result, err := b.client.GetObject(ctx, &oss.GetObjectRequest{Bucket: b.name, Key: oss.Ptr(latestKey)})
	if err != nil {
		var service *oss.ServiceError
		if errors.As(err, &service) && service.Code == "NoSuchKey" {
			return nil, nil
		}
		return nil, fmt.Errorf("读取 OSS 版本清单: %w", err)
	}
	defer result.Body.Close()
	data, err := io.ReadAll(io.LimitReader(result.Body, maxIndex+1))
	if err == nil && len(data) > maxIndex {
		err = errors.New("OSS 版本清单超过大小限制")
	}
	return data, err
}

func (b *releaseBucket) putAPK(ctx context.Context, file io.Reader, release manifest) error {
	_, err := b.client.PutObject(ctx, &oss.PutObjectRequest{
		Bucket: b.name, Key: oss.Ptr(release.apkKey()), Acl: oss.ObjectACLPublicRead,
		Body: file, ContentLength: oss.Ptr(release.Size),
		ContentType:        oss.Ptr("application/vnd.android.package-archive"),
		ContentDisposition: oss.Ptr(fmt.Sprintf("attachment; filename=Rewind-%s.apk", release.VersionName)),
		CacheControl:       oss.Ptr("public, max-age=31536000, immutable"),
	})
	return err
}

func (b *releaseBucket) putIndex(ctx context.Context, index []byte) error {
	_, err := b.client.PutObject(ctx, &oss.PutObjectRequest{
		Bucket: b.name, Key: oss.Ptr(latestKey), Acl: oss.ObjectACLPublicRead,
		Body: bytes.NewReader(index), ContentType: oss.Ptr("application/json"), CacheControl: oss.Ptr("no-store"),
	})
	return err
}

func verifyPublic(ctx context.Context, client *http.Client, address, expectedDigest string, size int64) error {
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, address, nil)
	if err != nil {
		return err
	}
	request.Header.Set("Cache-Control", "no-cache")
	result, err := client.Do(request)
	if err != nil {
		return err
	}
	defer result.Body.Close()
	if result.StatusCode != http.StatusOK {
		return fmt.Errorf("HTTP %d（请检查此对象的匿名读取权限）", result.StatusCode)
	}
	digest := sha256.New()
	actual, err := io.Copy(digest, io.LimitReader(result.Body, size+1))
	if err != nil {
		return err
	}
	if actual != size || fmt.Sprintf("%x", digest.Sum(nil)) != expectedDigest {
		return errors.New("下载内容的大小或 SHA-256 与上传文件不符")
	}
	return nil
}
