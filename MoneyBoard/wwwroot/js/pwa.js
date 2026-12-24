// アプリ更新時の再読み込み導線と、PWA起動の判定。service worker は使わない（#173）。
window.moneyboardPwa = {
    // 更新ダイアログ（#141）の「更新する」と常設の更新ボタン（#132）で共用。
    checkForUpdateAndReload: function () {
        window.location.reload();
    },
    // ホーム画面追加後のスタンドアロン起動か（#132：常設リロードボタンをPWA時のみ出すため）。
    // display-mode は Android/PC Chrome 等、navigator.standalone は iOS Safari 用のフォールバック。
    isStandalone: function () {
        return window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone === true;
    }
};
