const labels = {
  en: ['Checking for updates…','Downloading update','Will update when sending stops','Installing and restarting…','Update failed. Will retry automatically.'],
  'zh-Hans': ['正在检查更新…','正在下载更新','停止发送后自动更新','正在安装，即将重启…','更新失败，稍后自动重试'],
  'zh-Hant': ['正在檢查更新…','正在下載更新','停止傳送後自動更新','正在安裝，即將重新啟動…','更新失敗，稍後自動重試'],
  ja: ['更新を確認中…','更新をダウンロード中','送信停止後に自動更新','インストール後に再起動します…','更新失敗。自動で再試行します。'],
  de: ['Suche nach Updates…','Update wird geladen','Update nach Sendeende','Installation und Neustart…','Update fehlgeschlagen. Neuer Versuch folgt.'],
  th: ['กำลังตรวจสอบการอัปเดต…','กำลังดาวน์โหลดอัปเดต','อัปเดตเมื่อหยุดส่ง','กำลังติดตั้งและเริ่มใหม่…','อัปเดตไม่สำเร็จ จะลองใหม่อัตโนมัติ'],
  ru: ['Проверка обновлений…','Загрузка обновления','Обновление после остановки передачи','Установка и перезапуск…','Сбой обновления. Повторим позже.'],
  ko: ['업데이트 확인 중…','업데이트 다운로드 중','전송 중지 후 업데이트','설치 후 다시 시작합니다…','업데이트 실패. 자동으로 다시 시도합니다.'],
  vi: ['Đang kiểm tra bản cập nhật…','Đang tải bản cập nhật','Cập nhật khi dừng gửi','Đang cài đặt và khởi động lại…','Cập nhật thất bại. Sẽ tự động thử lại.'],
  fr: ['Recherche de mises à jour…','Téléchargement de la mise à jour','Mise à jour à la fin de l’envoi','Installation et redémarrage…','Échec de la mise à jour. Nouvel essai automatique.'],
  tr: ['Güncellemeler denetleniyor…','Güncelleme indiriliyor','Gönderim durunca güncellenecek','Yükleniyor ve yeniden başlatılıyor…','Güncelleme başarısız. Tekrar denenecek.'],
  es: ['Buscando actualizaciones…','Descargando actualización','Se actualizará al detener el envío','Instalando y reiniciando…','Error al actualizar. Se reintentará automáticamente.'],
  pt: ['A procurar atualizações…','A transferir atualização','Atualização ao parar o envio','A instalar e reiniciar…','Falha ao atualizar. Nova tentativa automática.'],
  id: ['Memeriksa pembaruan…','Mengunduh pembaruan','Pembaruan setelah pengiriman berhenti','Menginstal dan memulai ulang…','Pembaruan gagal. Akan dicoba lagi.'],
  it: ['Ricerca aggiornamenti…','Download aggiornamento','Aggiornamento al termine dell’invio','Installazione e riavvio…','Aggiornamento non riuscito. Nuovo tentativo automatico.'],
  uk: ['Перевірка оновлень…','Завантаження оновлення','Оновлення після зупинки надсилання','Встановлення та перезапуск…','Не вдалося оновити. Спробуємо ще раз.'],
  sv: ['Söker efter uppdateringar…','Hämtar uppdatering','Uppdaterar när sändningen stoppas','Installerar och startar om…','Uppdateringen misslyckades. Försöker igen.'],
  da: ['Søger efter opdateringer…','Henter opdatering','Opdaterer når afsendelsen stopper','Installerer og genstarter…','Opdatering mislykkedes. Prøver igen.'],
  pl: ['Sprawdzanie aktualizacji…','Pobieranie aktualizacji','Aktualizacja po zatrzymaniu wysyłania','Instalacja i ponowne uruchomienie…','Błąd aktualizacji. Próba zostanie ponowiona.']
};
export function updateLabel(language, update) {
  const index = ['checking','downloading','ready','installing','failed'].indexOf(update?.state);
  if (index < 0) return '';
  return (labels[language] ?? labels.en)[index] + (update.version ? ' v' + update.version : '');
}
