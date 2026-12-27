# Security Policy

日本語版は[セキュリティポリシー](#セキュリティポリシー)の節にあります。

## Supported versions

Only the latest minor release line receives security fixes: the minor series of the latest `vX.Y.Z` tag on `main`.

## Reporting a vulnerability

Report vulnerabilities privately through this repository's **Security** tab, using **Report a vulnerability** (GitHub private vulnerability reporting).
Do not describe vulnerabilities in public issues, pull requests, or discussions.

Please include:

- the affected version (tag or commit)
- a description of the vulnerability and its impact
- steps to reproduce, or a proof of concept
- any known workaround or suggested fix

## What to expect

- You will receive an acknowledgement within 7 days of your report.
- We aim to publish the fixed release within 90 days of the report, and within 30 days for a vulnerability rated critical or high.
- We will work with you on the fix and agree on a publication date.
- The vulnerability is disclosed when the fixed release is published, or 90 days after the report, whichever comes first.
- A GitHub security advisory is published together with the fixed release, and a CVE is requested through GitHub when appropriate.

---

# セキュリティポリシー

## 対象の版

セキュリティ修正の対象は、最新の minor のリリース系列（`main` の最新の `vX.Y.Z` タグの minor 系列）だけです。

## 報告の方法

脆弱性は、このリポジトリの **Security** タブにある **Report a vulnerability**（GitHub の private vulnerability reporting）から非公開で報告してください。
公開の issue、pull request、discussion には書かないでください。

報告には、影響を受ける版（タグまたはコミット）、脆弱性の内容と影響、再現手順か概念実証のコードを含めてください。
回避策や修正案が分かっていれば、それも書いてください。

## 報告後の流れ

- 報告から 7 日以内に受領を連絡します。
- 修正版は、報告から 90 日以内（重大度が Critical か High のものは 30 日以内）の公開を目標にします。
- 修正の進め方と公開日は、報告者と相談して決めます。
- 開示は、修正版の公開時か報告から 90 日後の、どちらか早いほうに行います。
- 修正版の公開と同時に GitHub のセキュリティアドバイザリを公開し、必要な場合は GitHub を通じて CVE を採番します。
