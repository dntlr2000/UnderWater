using System;               // DateTime으로 현재 날짜와 시간을 읽습니다.
using System.Globalization; // 날짜와 요일의 표시 언어를 지정합니다.
using TMPro;                // TextMeshProUGUI를 사용합니다.
using UnityEngine;          // MonoBehaviour와 Unity 시간을 사용합니다.

public class DateBar : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI dateText;
    [SerializeField] private TextMeshProUGUI dayText;
    [SerializeField] private TextMeshProUGUI timeText;

    private static DateTime StartDate = new DateTime(2100, 1, 1, 0, 0, 0); // 게임 시작 날짜와 시각입니다.
    //private double elapsedGameMinute;// 게임 내 경과 시간(초)

    private long lastDisplayedMinute = -1;
    private float nextRefreshTime = 5f;

    
    private void OnEnable()
    {
        lastDisplayedMinute = -1; // 이전 표시 기록을 초기화합니다.
        RefreshDisplay(); // 시계가 준비됐다면 바로 표시합니다.
    }

    private void Update()
    {
        //unscaledTime = 게임 실행 속도에 영향을 받지 않는 시간
        //if (Time.unscaledTime < nextRefreshTime)
            //return; // 다음 갱신 시점 전에는 텍스트를 변경하지 않습니다.

        //UpdateTime(); // 갱신 시점이 되면 현재 시간을 다시 읽습니다.
        RefreshDisplay(); // 게임 내 경과 시간을 표시합니다.)

    }

    private void UpdateTime() // 현실 시간 표시
    {
        DateTime now = DateTime.Now; //현재 날짜와 시간
        CultureInfo culture = CultureInfo.InvariantCulture; //영문 표기 고정

        if (dateText == null || dayText == null || timeText == null)
        {
            Debug.LogError("시간 표시 UI가 할당되지 않았습니다.");
            return;
        }
        
        dateText.text = now.ToString("yyyy. MM. dd", culture);
        dayText.text = now.ToString("dddd", culture); //요일 표시
        timeText.text = now.ToString("tt hh:mm", culture);

        nextRefreshTime = Time.unscaledTime + 1f; // 다음 갱신을 1초 뒤로 예약합니다.
    }

    // 게임 시작일을 월요일로 정한 요일 순서
    private static readonly string[] GameWeekdays =
    {
    "Monday", "Tuesday", "Wednesday", "Thursday",
    "Friday", "Saturday", "Sunday"
};

    // 경과한 게임 시간을 날짜·게임 전용 요일·시각으로 표시합니다.
    private void RefreshDisplay()
    {
        if (dateText == null && dayText == null && timeText == null)
            return; // 텍스트가 연결되지 않았으면 중단합니다.

        GameTimeManager clock = GameTimeManager.Instance; // 게임 시계를 가져옵니다.

        if (clock == null || !clock.IsInitialized)
            return; // 저장 데이터가 연결될 때까지 기다립니다.

        double elapsedSeconds = clock.ElapsedGameSeconds; // 경과 시간을 읽습니다.

        long currentMinute = (long)Math.Floor(elapsedSeconds / 60d); // 경과 초를 경과 분으로 변환합니다.

        DateTime currentDate = StartDate.AddSeconds(elapsedSeconds); // 시작 날짜에 경과 시간을 더하여 현재 게임 날짜를 구합니다.

        long passedDays = (long)Math.Floor(elapsedSeconds / 86400d); // 시작일부터 완전히 지난 일수를 계산합니다.

        int weekdayIndex = (int)(passedDays % 7); // 월요일부터 7일마다 반복할 요일 위치를 계산합니다.

        CultureInfo culture = CultureInfo.InvariantCulture;// 실행 환경에 관계없이 같은 날짜 형식을 사용합니다.

        if (dateText != null) dateText.text = currentDate.ToString("yyyy. MM. dd", culture); // 날짜를 2100. 01. 01 형식으로 표시합니다.

        if (dayText != null) dayText.text = GameWeekdays[weekdayIndex]; // 실제 달력의 요일 대신 게임 전용 요일을 표시합니다.

        if (timeText != null) timeText.text = currentDate.ToString("HH:mm", culture);// 시각을 00:00 형식의 24시간제로 표시합니다.

        lastDisplayedMinute = currentMinute; // 이번에 표시한 분을 기억합니다.
    }

}
