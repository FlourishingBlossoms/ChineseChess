using UnityEngine;
using System.IO;

public class ToolManager : MonoBehaviour
{
    public static ToolManager Instance { get; private set; }

    public static int ChangeToLineX(float x)
    {
        // �����Ǳ�׼�ĵȼ�಼�֣�X����Ϊ0.5
        // ���ǲ���ʹ��Ӳ�������䣬���Ǽ��㡰���ĸ����ĵ������

        // 1. ���������ϵ�����������������
        // x / 0.5f �õ�������������ĵ�ƫ����
        // + 4 ����Ϊ�����У���4�У���������0��������4
        float colFloat = x / 0.5f + 4f;

        // 2. ��������õ������������
        int col = Mathf.RoundToInt(colFloat);

        // 3. �ݲ���
        // ������λ����������ĵ��ʵ�ʾ���
        float centerX = (col - 4) * 0.5f;
        float distance = Mathf.Abs(x - centerX);

        // �������С��0.25f��������ӵ�һ�룩���������̷�Χ��(0-8)����Ϸ�
        if (distance <= 0.25f && col >= 0 && col <= 8)
        {
            return col;
        }

        // #region agent log
        try
        {
            string json = "{\"sessionId\":\"bfce23\",\"runId\":\"pre-fix\",\"hypothesisId\":\"H3\",\"location\":\"ToolManager.cs:ChangeToLineX\",\"message\":\"ChangeToLineX out of range\",\"data\":\"x=" + x.ToString() + ", col=" + col.ToString() + ", distance=" + distance.ToString() + "\",\"timestamp\":" + System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "}";
            File.AppendAllText("debug-bfce23.log", json + "\n");
        }
        catch {}
        // #endregion

        return -1; // ������Χ��ƫ��̫Զ
    }
    public static int ChangeToLineY(float y)
    {
        // Y���ǲ������࣬������Ҫ�г�ÿ�����ĵ�
        // ������Դ���� ChangeBackY �����еĶ���
        float[] centers = new float[]
        {
        -2.2f,  // Row 0
        -1.7f,  // Row 1
        -1.2f,  // Row 2
        -0.75f, // Row 3
        -0.2f,  // Row 4
         0.3f,  // Row 5
         0.75f, // Row 6
         1.25f, // Row 7
         1.75f, // Row 8
         2.3f   // Row 9
        };

        // �����������ĵ㣬�ҵ���������ݲΧ�ڵ���һ��
        float tolerance = 0.25f; // �����ݲ�ķ�֮һ������

        for (int i = 0; i < centers.Length; i++)
        {
            // ������λ���뵱ǰ�����ĵ�ľ���
            if (Mathf.Abs(y - centers[i]) <= tolerance)
            {
                return i; // �ҵ�ƥ�����
            }
        }

        // #region agent log
        try
        {
            string json = "{\"sessionId\":\"bfce23\",\"runId\":\"pre-fix\",\"hypothesisId\":\"H3\",\"location\":\"ToolManager.cs:ChangeToLineY\",\"message\":\"ChangeToLineY out of range\",\"data\":\"y=" + y.ToString() + "\",\"timestamp\":" + System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "}";
            File.AppendAllText("debug-bfce23.log", json + "\n");
        }
        catch {}
        // #endregion

        return -1; // δƥ��
    }
    public static float ChangeBackX(int LogX)
    {
        float temp1 = (LogX - 4) * 0.5f;
        return temp1;
    }

    // �������޸�Ϊ LogY����ȷ��ʾ����������
    public static float ChangeBackY(int LogY)
    {
        float temp1;
        if (LogY == 0) { temp1 = -2.2f; }
        else if (LogY == 1) { temp1 = -1.7f; }
        else if (LogY == 2) { temp1 = -1.2f; }
        else if (LogY == 3) { temp1 = -0.75f; }
        else if (LogY == 4) { temp1 = -0.2f; }
        else if (LogY == 5) { temp1 = 0.3f; }
        else if (LogY == 6) { temp1 = 0.75f; }
        else if (LogY == 7) { temp1 = 1.25f; }
        else if (LogY == 8) { temp1 = 1.75f; }
        else { temp1 = 2.3f; }

        return temp1;
    }
    // �߼����в�(LogY)����ʮλ���в�(LogX)���ڸ�λ
    public static int Relation(int LogX1, int LogY1, int LogX2, int LogY2)
    {
        return Mathf.Abs(LogY1 - LogY2) * 10 + Mathf.Abs(LogX1 - LogX2);
    }

    /*
    ������� 10��LogY��1��LogX��0 -> ��ֱ�����ƶ�һ����ֱ�ߣ���
    ������� 1��LogY��0��LogX��1 -> ˮƽ�����ƶ�һ��
    ������� 11��LogY��1��LogX��1 -> �Խ����ƶ�һ��ʿ/��/�����߷�����
    ������� 22��LogY��2��LogX��2 -> ����
    ������� 21��LogY��2��LogX��1 -> �����ա�
     */
    public static int GetChessId(int LogX, int LogY)
    {
        float VecX = ToolManager.ChangeBackX(LogX);
        float VecY = ToolManager.ChangeBackY(LogY);

        for (int i = 0; i < 32; i++)
        {
            // �����Լ�飺ȷ������Ԫ����Ч
            if (ChessManager.ChessArray[i] != null &&
                !ChessManager.ChessArray[i].Is_Dead)
            {
                // ʹ�� Mathf.Abs ������Բ�ֵ�����ⷽ������
                if (Mathf.Abs(ChessManager.ChessArray[i].Vec_X - VecX) < 0.25f &&
                    Mathf.Abs(ChessManager.ChessArray[i].Vec_Y - VecY) < 0.25f)
                {
                    return ChessManager.ChessArray[i].Id;
                }
            }
        }
        return -1;
    }


    public static int GetChessId(GameObject obj)
    {
        // ��ȫ���
        if (obj == null) return -1;

        for (int i = 0; i < 32; i++)
        {
            // �������Ԫ�ز�Ϊ�գ���δ�������Ҷ����������
            if (ChessManager.ChessArray[i] != null &&
                !ChessManager.ChessArray[i].Is_Dead &&
                ChessManager.ChessArray[i].Obj == obj)
            {
                return ChessManager.ChessArray[i].Id;
            }
        }
        return -1;
    }


    public static int CountLineChess(int StartLogX, int StartLogY, int EndLogX, int EndLogY)
    {
        int count = 0;

        if (StartLogX == EndLogX)
        {
            int minLogY = Mathf.Min(StartLogY, EndLogY);
            int maxLogY = Mathf.Max(StartLogY, EndLogY);

            for (int i = minLogY + 1; i < maxLogY; i++)
            {
                if (GetChessId(StartLogX, i) != -1) { count++; }
            }
            return count;
        }
        else if (StartLogY == EndLogY)
        {
            int minLogX = Mathf.Min(StartLogX, EndLogX);
            int maxLogX = Mathf.Max(StartLogX, EndLogX);

            for (int i = minLogX + 1; i < maxLogX; i++)
            {
                if (GetChessId(i, StartLogY) != -1) { count++; }
            }
            return count;
        }
        else
        {
            return -1;
        }
    }
    public void UpdateChess(int id, float vec_x, float vec_y)
    {
      ChessManager.  ChessArray[id].Vec_X = vec_x;
        ChessManager.ChessArray[id].Vec_Y = vec_y;
    }
    public void UpdateChess(int id, bool is_dead)
    {
        ChessManager.ChessArray[id].Is_Dead = is_dead;
    }

}
