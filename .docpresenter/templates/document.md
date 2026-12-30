---
document: {{number}}
title: {{title}}
version: 0.1
status: draft
author: ""
updated: {{today}}
theme: default
output: [html, pdf]
contents: true
---

# {{title}}

## 概要 {#sec-overview}

### 目的 {#sec-purpose}

本書は、〈対象システム・機能〉の設計を示す。

### 対象範囲 {#sec-scope}

本書が扱う範囲は次のとおりとする。

- 〈対象に含めるもの〉

次のものは本書の対象外とする。

- 〈対象に含めないもの〉

### 用語 {#sec-terms}

本書で用いる用語を @tbl-glossary に示す。

@import "{{root}}shared/glossary.table" {#tbl-glossary caption="用語集"}

---

@import "{{name}}/revision.md"
