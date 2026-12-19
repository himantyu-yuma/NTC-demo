---
name: remove-background
description: trainer/input_images/gemini の白背景の家具画像 (JPEG) を、外周フラッドフィルで背景を透過した PNG にして trainer/input_images/processed に出力し、結果を確認する。「背景を透過して」「家具画像を追加した」「processed を作り直して」「白が残っている」と言われたときに使う。
---

# 家具画像の背景透過

`trainer/remove_background.py` で背景を透過し、マゼンタ背景の一覧画像で結果を確認する。

## 前提

- 入力: `trainer/input_images/gemini/`。出力: `trainer/input_images/processed/` に同じファイル名の PNG。
- ファイル名は `<家具名>_type_<a〜d>` にする。家具名は `bed`、`sofa`、`low_table`、`bookshelf`、`potted_plant`、`stool`、`rug`。Gemini のランダムなファイル名のままなら、画像を見て対応付けを提案し、ユーザーが承認してからリネームする。
- Python は `trainer/.venv/bin/python` を使う。サンドボックス内では `uv run` が uv のキャッシュに書き込めず失敗する。
- 一覧画像などの一時ファイルは `$TMPDIR` に書く。

## 手順

### 1. 対象を決める

`ls trainer/input_images/gemini trainer/input_images/processed` で、PNG がまだないファイルや名前が規則に合わないファイルを確認する。

- 新しく追加された画像だけを処理するときは `--only` で名前を指定する。処理済みのファイルは作り直さない。
- 全体を作り直すときは `--only` を付けない。

### 2. 透過する

```
cd trainer
.venv/bin/python remove_background.py --only bed_type_a sofa_type_b
```

主なオプション:

| オプション | デフォルト | 内容 |
|---|---|---|
| `--tolerance` | 24 | 背景とみなす背景色との差 (0-255)。JPEG ノイズで背景が残るなら大きくする |
| `--feather` | 2 | 半透明にする縁の幅 (px) |
| `--min-hole-area` | 1000 | `FILL_ENCLOSED` のファイルで透明にする、囲まれた背景の最小面積 (px) |

### 3. 確認する

```
trainer/.venv/bin/python .claude/skills/remove-background/scripts/check_processed.py \
  --input trainer/input_images/processed --sheet $TMPDIR/sheet.png --only bed_type_a sofa_type_b
```

出力された一覧画像を Read で見て、次を確認する。

- 絵柄がファイル名の家具・タイプと合っている。
- 家具の周りに白いフチや背景が残っていない。
- 「残った白」が数万 px ある画像は、脚の間や棚の奥など、家具に囲まれた背景が残っている。`--crop` を付けて拡大した一覧画像で場所を確認する。数百〜数千 px は、ハイライトや白い家具の塗りであることが多い。

### 4. 囲まれた背景が残った画像を直す

外周フラッドフィルは、外周とつながっていない背景を透明にしない。残った画像だけ、次の手順で直す。

1. `trainer/remove_background.py` の `FILL_ENCLOSED` にファイル名 (拡張子なし) を追加する。
2. その画像だけ `--only` で作り直し、手順 3 で白が消えたことを確認する。家具自体の白まで消えたら `--min-hole-area` を大きくする。

`FILL_ENCLOSED` を全ファイルに広げない。白い家具 (`low_table_type_d` など) の天板やハイライトまで透明になる。

### 5. ほかの画像が変わっていないことを確認する

全体を作り直したときやスクリプトを変更したときは、実行前後の PNG のハッシュを比べる。対象以外のファイルのハッシュが変わっていたら、原因を調べてユーザーに報告する。

```
md5 -r trainer/input_images/processed/*.png > $TMPDIR/before.md5
# スクリプトを実行する
md5 -r trainer/input_images/processed/*.png > $TMPDIR/after.md5
diff $TMPDIR/before.md5 $TMPDIR/after.md5
```

## 報告

- 処理したファイル数と出力先
- 一覧画像で見つけた問題 (残った背景、名前と絵柄の不一致) と、直したかどうか
- `FILL_ENCLOSED` に追加したファイル
- 学習するときは `train.py --input input_images/processed` を指定する必要があること (`train.py` は `--input` を省略すると `input_images/*.png` だけを読む)
