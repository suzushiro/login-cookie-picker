# Cookie メタデータ ブラウザ

Windows用のローカルブラウザです。表示中のアプリ内ブラウザ・プロファイルにあるCookieについて、名前、Domain、Path、有効期限、HttpOnly、Secure、SameSiteを一覧表示します。

## 実行

`publish\CookieMetadataBrowser.exe`をダブルクリックしてください。Microsoft Edge WebView2 Runtimeが必要です（通常のWindows 10/11環境には導入済みです）。

## ソースからビルド

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\build.ps1
```
