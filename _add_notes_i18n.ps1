# 为记事卡片添加 i18n 键到所有语言文件
$langDir = "[redacted-local-path]"
$files = Get-ChildItem $langDir -Filter "*.json" | Where-Object { $_.Name -ne "_legacy.json" }

# 各语言的翻译
$translations = @{
    "zh-CN" = @{
        "common.notes" = "记事"
        "notes.empty" = "(空)"
        "notes.switchToEdit" = "编辑源码"
        "notes.switchToPreview" = "渲染预览"
        "notes.copyAllText" = "复制全文"
        "notes.pasteImageFailed" = "图片插入失败，请重试"
        "notes.deleteNote" = "删除记事"
        "notes.addNote" = "+ 添加记事"
        "notes.noNotesClick" = "(暂无记事，点击添加)"
    }
    "zh-TW" = @{
        "common.notes" = "記事"
        "notes.empty" = "(空)"
        "notes.switchToEdit" = "編輯原始碼"
        "notes.switchToPreview" = "渲染預覽"
        "notes.copyAllText" = "複製全文"
        "notes.pasteImageFailed" = "圖片插入失敗，請重試"
        "notes.deleteNote" = "刪除記事"
        "notes.addNote" = "+ 新增記事"
        "notes.noNotesClick" = "(尚無記事，按一下新增)"
    }
    "en" = @{
        "common.notes" = "Notes"
        "notes.empty" = "(empty)"
        "notes.switchToEdit" = "Edit source"
        "notes.switchToPreview" = "Preview"
        "notes.copyAllText" = "Copy all"
        "notes.pasteImageFailed" = "Image paste failed, please retry"
        "notes.deleteNote" = "Delete note"
        "notes.addNote" = "+ Add note"
        "notes.noNotesClick" = "(No notes yet, click to add)"
    }
    "ja" = @{
        "common.notes" = "メモ"
        "notes.empty" = "(空)"
        "notes.switchToEdit" = "ソース編集"
        "notes.switchToPreview" = "プレビュー"
        "notes.copyAllText" = "全文コピー"
        "notes.pasteImageFailed" = "画像の貼り付けに失敗しました"
        "notes.deleteNote" = "メモを削除"
        "notes.addNote" = "+ メモを追加"
        "notes.noNotesClick" = "(メモなし、クリックして追加)"
    }
    "ko" = @{
        "common.notes" = "메모"
        "notes.empty" = "(비어 있음)"
        "notes.switchToEdit" = "소스 편집"
        "notes.switchToPreview" = "미리보기"
        "notes.copyAllText" = "전체 복사"
        "notes.pasteImageFailed" = "이미지 붙여넣기 실패, 다시 시도하세요"
        "notes.deleteNote" = "메모 삭제"
        "notes.addNote" = "+ 메모 추가"
        "notes.noNotesClick" = "(메모 없음, 클릭하여 추가)"
    }
    "de" = @{
        "common.notes" = "Notizen"
        "notes.empty" = "(leer)"
        "notes.switchToEdit" = "Quelltext bearbeiten"
        "notes.switchToPreview" = "Vorschau"
        "notes.copyAllText" = "Alles kopieren"
        "notes.pasteImageFailed" = "Bild einfügen fehlgeschlagen"
        "notes.deleteNote" = "Notiz löschen"
        "notes.addNote" = "+ Notiz hinzufügen"
        "notes.noNotesClick" = "(Keine Notizen, klicken zum Hinzufügen)"
    }
    "es" = @{
        "common.notes" = "Notas"
        "notes.empty" = "(vacío)"
        "notes.switchToEdit" = "Editar fuente"
        "notes.switchToPreview" = "Vista previa"
        "notes.copyAllText" = "Copiar todo"
        "notes.pasteImageFailed" = "Error al insertar imagen"
        "notes.deleteNote" = "Eliminar nota"
        "notes.addNote" = "+ Añadir nota"
        "notes.noNotesClick" = "(Sin notas, clic para añadir)"
    }
    "fr" = @{
        "common.notes" = "Notes"
        "notes.empty" = "(vide)"
        "notes.switchToEdit" = "Modifier la source"
        "notes.switchToPreview" = "Aperçu"
        "notes.copyAllText" = "Tout copier"
        "notes.pasteImageFailed" = "Échec de l'insertion d'image"
        "notes.deleteNote" = "Supprimer la note"
        "notes.addNote" = "+ Ajouter une note"
        "notes.noNotesClick" = "(Aucune note, cliquer pour ajouter)"
    }
    "it" = @{
        "common.notes" = "Note"
        "notes.empty" = "(vuoto)"
        "notes.switchToEdit" = "Modifica sorgente"
        "notes.switchToPreview" = "Anteprima"
        "notes.copyAllText" = "Copia tutto"
        "notes.pasteImageFailed" = "Inserimento immagine fallito"
        "notes.deleteNote" = "Elimina nota"
        "notes.addNote" = "+ Aggiungi nota"
        "notes.noNotesClick" = "(Nessuna nota, clicca per aggiungere)"
    }
    "pt-BR" = @{
        "common.notes" = "Notas"
        "notes.empty" = "(vazio)"
        "notes.switchToEdit" = "Editar fonte"
        "notes.switchToPreview" = "Pré-visualização"
        "notes.copyAllText" = "Copiar tudo"
        "notes.pasteImageFailed" = "Falha ao inserir imagem"
        "notes.deleteNote" = "Excluir nota"
        "notes.addNote" = "+ Adicionar nota"
        "notes.noNotesClick" = "(Sem notas, clique para adicionar)"
    }
    "ru" = @{
        "common.notes" = "Заметки"
        "notes.empty" = "(пусто)"
        "notes.switchToEdit" = "Редактировать исходник"
        "notes.switchToPreview" = "Предпросмотр"
        "notes.copyAllText" = "Копировать всё"
        "notes.pasteImageFailed" = "Не удалось вставить изображение"
        "notes.deleteNote" = "Удалить заметку"
        "notes.addNote" = "+ Добавить заметку"
        "notes.noNotesClick" = "(Нет заметок, нажмите для добавления)"
    }
    "tr" = @{
        "common.notes" = "Notlar"
        "notes.empty" = "(boş)"
        "notes.switchToEdit" = "Kaynağı düzenle"
        "notes.switchToPreview" = "Önizleme"
        "notes.copyAllText" = "Tümünü kopyala"
        "notes.pasteImageFailed" = "Resim ekleme başarısız"
        "notes.deleteNote" = "Notu sil"
        "notes.addNote" = "+ Not ekle"
        "notes.noNotesClick" = "(Not yok, eklemek için tıklayın)"
    }
    "pl" = @{
        "common.notes" = "Notatki"
        "notes.empty" = "(pusto)"
        "notes.switchToEdit" = "Edytuj źródło"
        "notes.switchToPreview" = "Podgląd"
        "notes.copyAllText" = "Kopiuj wszystko"
        "notes.pasteImageFailed" = "Nie udało się wstawić obrazu"
        "notes.deleteNote" = "Usuń notatkę"
        "notes.addNote" = "+ Dodaj notatkę"
        "notes.noNotesClick" = "(Brak notatek, kliknij aby dodać)"
    }
}

foreach ($file in $files) {
    $lang = $file.BaseName
    if (-not $translations.ContainsKey($lang)) {
        Write-Host "SKIP: $lang (no translations defined)"
        continue
    }
    
    $content = Get-Content $file.FullName -Raw -Encoding UTF8
    $json = $content | ConvertFrom-Json -AsHashtable
    
    $added = 0
    foreach ($key in $translations[$lang].Keys) {
        if (-not $json.ContainsKey($key)) {
            $json[$key] = $translations[$lang][$key]
            $added++
        }
    }
    
    if ($added -gt 0) {
        # Sort keys and write back
        $sorted = [ordered]@{}
        foreach ($k in ($json.Keys | Sort-Object)) {
            $sorted[$k] = $json[$k]
        }
        $output = $sorted | ConvertTo-Json -Depth 10
        # Ensure UTF-8 with BOM for files that had it
        [System.IO.File]::WriteAllText($file.FullName, $output + "`n", [System.Text.UTF8Encoding]::new($false))
        Write-Host "OK: $($file.Name) (+$added keys)"
    } else {
        Write-Host "SKIP: $($file.Name) (all keys already exist)"
    }
}
