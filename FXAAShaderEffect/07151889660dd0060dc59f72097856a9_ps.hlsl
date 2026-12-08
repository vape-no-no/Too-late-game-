cbuffer Globals : register(b0)
{
    float2 Globals_1_Texture0TexelSize : packoffset(c0);
};

Texture2D<float4> Texturing_Texture0 : register(t0);
SamplerState Texturing_LinearSampler : register(s0);

static float4 out_PS_ColorTarget;
static float2 in_PS_TexCoord;

struct SPIRV_Cross_Input
{
    float2 in_PS_TexCoord : TEXCOORD0;
};

struct SPIRV_Cross_Output
{
    float4 out_PS_ColorTarget : SV_Target0;
};

void frag_main()
{
    float2 _1445 = Globals_1_Texture0TexelSize;
    float4 _2814;
    do
    {
        float2 _1478;
        _1478.x = in_PS_TexCoord.x;
        _1478.y = in_PS_TexCoord.y;
        float4 _1594 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f);
        float4 _1479 = _1594;
        float4 _1481 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(0, 1));
        float4 _1483 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(1, 0));
        float4 _1485 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(0, -1));
        float4 _1487 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(-1, 0));
        float _1641 = max(max(_1485.w, _1487.w), max(_1483.w, max(_1481.w, _1479.w)));
        float _1650 = _1641 - min(min(_1485.w, _1487.w), min(_1483.w, min(_1481.w, _1479.w)));
        if (_1650 < max(0.031199999153614044189453125f, _1641 * 0.063000001013278961181640625f))
        {
            _2814 = _1594;
            break;
        }
        float4 _1501 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(-1, -1));
        float4 _1503 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(1, 1));
        float4 _1505 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(1, -1));
        float4 _1507 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f, int2(-1, 1));
        float _1687 = _1485.w + _1481.w;
        float _1690 = _1487.w + _1483.w;
        float _1708 = _1505.w + _1503.w;
        float _1722 = _1501.w + _1507.w;
        bool _1761 = (abs(((-2.0f) * _1487.w) + _1722) + ((abs(((-2.0f) * _1479.w) + _1687) * 2.0f) + abs(((-2.0f) * _1483.w) + _1708))) >= (abs(((-2.0f) * _1481.w) + (_1507.w + _1503.w)) + ((abs(((-2.0f) * _1479.w) + _1690) * 2.0f) + abs(((-2.0f) * _1485.w) + (_1501.w + _1505.w))));
        float _2560;
        if (!_1761)
        {
            _2560 = _1487.w;
        }
        else
        {
            _2560 = _1485.w;
        }
        float _2562;
        if (!_1761)
        {
            _2562 = _1483.w;
        }
        else
        {
            _2562 = _1481.w;
        }
        float _2564;
        if (_1761)
        {
            _2564 = _1445.y;
        }
        else
        {
            _2564 = _1445.x;
        }
        float _1789 = _2560 - _1479.w;
        float _1793 = _2562 - _1479.w;
        bool _1806 = abs(_1789) >= abs(_1793);
        float _2571;
        if (_1806)
        {
            _2571 = -_2564;
        }
        else
        {
            _2571 = _2564;
        }
        float _1821 = clamp(abs(((((_1687 + _1690) * 2.0f) + (_1722 + _1708)) * 0.083333335816860198974609375f) - _1479.w) * (1.0f / _1650), 0.0f, 1.0f);
        float2 _1538;
        _1538.x = _1478.x;
        _1538.y = _1478.y;
        float2 _1539;
        float _2567;
        if (!_1761)
        {
            _2567 = 0.0f;
        }
        else
        {
            _2567 = _1445.x;
        }
        _1539.x = _2567;
        float _2568;
        if (_1761)
        {
            _2568 = 0.0f;
        }
        else
        {
            _2568 = _1445.y;
        }
        _1539.y = _2568;
        if (!_1761)
        {
            _1538.x += (_2571 * 0.5f);
        }
        if (_1761)
        {
            _1538.y += (_2571 * 0.5f);
        }
        float2 _1542;
        _1542.x = _1538.x - _1539.x;
        _1542.y = _1538.y - _1539.y;
        float2 _1543;
        _1543.x = _1538.x + _1539.x;
        _1543.y = _1538.y + _1539.y;
        float4 _1546 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1542, 0.0f);
        float4 _1549 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1543, 0.0f);
        float _2573;
        if (!_1806)
        {
            _2573 = _2562 + _1479.w;
        }
        else
        {
            _2573 = _2560 + _1479.w;
        }
        float _1915 = max(abs(_1789), abs(_1793)) * 0.25f;
        float _1923 = (((-2.0f) * _1821) + 3.0f) * (_1821 * _1821);
        bool _1925 = (_1479.w - (_2573 * 0.5f)) < 0.0f;
        float _1929 = _1546.w - (_2573 * 0.5f);
        float _1933 = _1549.w - (_2573 * 0.5f);
        bool _1937 = abs(_1929) >= _1915;
        bool _1941 = abs(_1933) >= _1915;
        if (!_1937)
        {
            _1542.x -= (_1539.x * 1.5f);
        }
        if (!_1937)
        {
            _1542.y -= (_1539.y * 1.5f);
        }
        if (!_1941)
        {
            _1543.x += (_1539.x * 1.5f);
        }
        if (!_1941)
        {
            _1543.y += (_1539.y * 1.5f);
        }
        float _2743;
        float _2757;
        if ((!_1937) || (!_1941))
        {
            float _2595;
            if (!_1937)
            {
                float4 _1557 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1542.xy, 0.0f);
                _2595 = _1557.w;
            }
            else
            {
                _2595 = _1929;
            }
            float _2609;
            if (!_1941)
            {
                float4 _1558 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1543.xy, 0.0f);
                _2609 = _1558.w;
            }
            else
            {
                _2609 = _1933;
            }
            float _2617;
            if (!_1937)
            {
                _2617 = _2595 - (_2573 * 0.5f);
            }
            else
            {
                _2617 = _2595;
            }
            float _2618;
            if (!_1941)
            {
                _2618 = _2609 - (_2573 * 0.5f);
            }
            else
            {
                _2618 = _2609;
            }
            bool _2030 = abs(_2617) >= _1915;
            bool _2034 = abs(_2618) >= _1915;
            if (!_2030)
            {
                _1542.x -= (_1539.x * 2.0f);
            }
            if (!_2030)
            {
                _1542.y -= (_1539.y * 2.0f);
            }
            if (!_2034)
            {
                _1543.x += (_1539.x * 2.0f);
            }
            if (!_2034)
            {
                _1543.y += (_1539.y * 2.0f);
            }
            float _2744;
            float _2758;
            if ((!_2030) || (!_2034))
            {
                float _2633;
                if (!_2030)
                {
                    float4 _1559 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1542.xy, 0.0f);
                    _2633 = _1559.w;
                }
                else
                {
                    _2633 = _2617;
                }
                float _2648;
                if (!_2034)
                {
                    float4 _1560 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1543.xy, 0.0f);
                    _2648 = _1560.w;
                }
                else
                {
                    _2648 = _2618;
                }
                float _2656;
                if (!_2030)
                {
                    _2656 = _2633 - (_2573 * 0.5f);
                }
                else
                {
                    _2656 = _2633;
                }
                float _2657;
                if (!_2034)
                {
                    _2657 = _2648 - (_2573 * 0.5f);
                }
                else
                {
                    _2657 = _2648;
                }
                bool _2123 = abs(_2656) >= _1915;
                bool _2127 = abs(_2657) >= _1915;
                if (!_2123)
                {
                    _1542.x -= (_1539.x * 2.0f);
                }
                if (!_2123)
                {
                    _1542.y -= (_1539.y * 2.0f);
                }
                if (!_2127)
                {
                    _1543.x += (_1539.x * 2.0f);
                }
                if (!_2127)
                {
                    _1543.y += (_1539.y * 2.0f);
                }
                float _2745;
                float _2759;
                if ((!_2123) || (!_2127))
                {
                    float _2672;
                    if (!_2123)
                    {
                        float4 _1561 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1542.xy, 0.0f);
                        _2672 = _1561.w;
                    }
                    else
                    {
                        _2672 = _2656;
                    }
                    float _2687;
                    if (!_2127)
                    {
                        float4 _1562 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1543.xy, 0.0f);
                        _2687 = _1562.w;
                    }
                    else
                    {
                        _2687 = _2657;
                    }
                    float _2695;
                    if (!_2123)
                    {
                        _2695 = _2672 - (_2573 * 0.5f);
                    }
                    else
                    {
                        _2695 = _2672;
                    }
                    float _2696;
                    if (!_2127)
                    {
                        _2696 = _2687 - (_2573 * 0.5f);
                    }
                    else
                    {
                        _2696 = _2687;
                    }
                    bool _2216 = abs(_2695) >= _1915;
                    bool _2220 = abs(_2696) >= _1915;
                    if (!_2216)
                    {
                        _1542.x -= (_1539.x * 2.0f);
                    }
                    if (!_2216)
                    {
                        _1542.y -= (_1539.y * 2.0f);
                    }
                    if (!_2220)
                    {
                        _1543.x += (_1539.x * 2.0f);
                    }
                    if (!_2220)
                    {
                        _1543.y += (_1539.y * 2.0f);
                    }
                    float _2746;
                    float _2760;
                    if ((!_2216) || (!_2220))
                    {
                        float _2711;
                        if (!_2216)
                        {
                            float4 _1563 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1542.xy, 0.0f);
                            _2711 = _1563.w;
                        }
                        else
                        {
                            _2711 = _2695;
                        }
                        float _2726;
                        if (!_2220)
                        {
                            float4 _1564 = Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1543.xy, 0.0f);
                            _2726 = _1564.w;
                        }
                        else
                        {
                            _2726 = _2696;
                        }
                        float _2734;
                        if (!_2216)
                        {
                            _2734 = _2711 - (_2573 * 0.5f);
                        }
                        else
                        {
                            _2734 = _2711;
                        }
                        float _2735;
                        if (!_2220)
                        {
                            _2735 = _2726 - (_2573 * 0.5f);
                        }
                        else
                        {
                            _2735 = _2726;
                        }
                        bool _2309 = abs(_2734) >= _1915;
                        bool _2313 = abs(_2735) >= _1915;
                        if (!_2309)
                        {
                            _1542.x -= (_1539.x * 8.0f);
                        }
                        if (!_2309)
                        {
                            _1542.y -= (_1539.y * 8.0f);
                        }
                        if (!_2313)
                        {
                            _1543.x += (_1539.x * 8.0f);
                        }
                        if (!_2313)
                        {
                            _1543.y += (_1539.y * 8.0f);
                        }
                        _2760 = _2735;
                        _2746 = _2734;
                    }
                    else
                    {
                        _2760 = _2696;
                        _2746 = _2695;
                    }
                    _2759 = _2760;
                    _2745 = _2746;
                }
                else
                {
                    _2759 = _2657;
                    _2745 = _2656;
                }
                _2758 = _2759;
                _2744 = _2745;
            }
            else
            {
                _2758 = _2618;
                _2744 = _2617;
            }
            _2757 = _2758;
            _2743 = _2744;
        }
        else
        {
            _2757 = _1933;
            _2743 = _1929;
        }
        float _2754;
        if (!_1761)
        {
            _2754 = _1478.y - _1542.y;
        }
        else
        {
            _2754 = _1478.x - _1542.x;
        }
        float _2751;
        if (!_1761)
        {
            _2751 = _1543.y - _1478.y;
        }
        else
        {
            _2751 = _1543.x - _1478.x;
        }
        bool _2765;
        if (_2754 < _2751)
        {
            _2765 = (_2743 < 0.0f) != _1925;
        }
        else
        {
            _2765 = (_2757 < 0.0f) != _1925;
        }
        float _2766;
        if (_2765)
        {
            _2766 = (min(_2754, _2751) * ((-1.0f) / (_2751 + _2754))) + 0.5f;
        }
        else
        {
            _2766 = 0.0f;
        }
        float _2436 = max(_2766, (_1923 * _1923) * 0.75f);
        if (!_1761)
        {
            _1478.x += (_2436 * _2571);
        }
        if (_1761)
        {
            _1478.y += (_2436 * _2571);
        }
        _2814 = float4(Texturing_Texture0.SampleLevel(Texturing_LinearSampler, _1478, 0.0f).xyz, _1479.w);
        break;
    } while(false);
    out_PS_ColorTarget = _2814;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
